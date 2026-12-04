//-----------------------------------------------------------------------------
// Filename: worker_threads.cs
//
// Description: The port's VPxWorkerInterface (vpx_util/vpx_thread.h) and the
// loop filter's row synchronisation (vp9/common/vp9_thread_common.c's
// sync_read and sync_write).
//
// The port is translated with CONFIG_MULTITHREAD 0, which leaves out the
// mutexes and condition variables libvpx guards its shared state with. A job
// runs on its worker's own thread when its hook is one libvpx's threads run
// without taking a lock, and on the launching thread otherwise (as the
// CONFIG_MULTITHREAD 0 build runs every job). The threaded hooks:
//  - vp9_ethread.c's enc_worker_hook: tile after tile of the frame (tiles are
//    independent and each worker has its own ThreadData, merged afterwards);
//  - vp9_bitstream.c's encode_tile_worker: one tile's tokens into its own buffer;
//  - vp9_thread_common.c's loop_filter_row_worker: superblock rows of the loop
//    filter, each waiting on the row above (lf_sync_read and lf_sync_write
//    below, on cur_sb_col as libvpx's sync_read and sync_write do under their
//    mutexes, though a superblock at a time). Run one after another instead, a
//    worker would filter its rows before the rows above them, so these always
//    get their threads;
//  - vp9_decodeframe.c's tile_worker_hook: the decoder's tile columns (each
//    worker has its own TileWorkerData), unless lpf_mt_opt has the workers
//    share the loop filter's rows too;
//  - vp9_loopfilter.c's vp9_loop_filter_worker: the single tile column
//    decoder's loop filter, a superblock row behind the rows being decoded;
//  - vp9_ethread.c's enc_row_mt_worker_hook: row based multi-threading, each
//    worker taking superblock rows off the tiles' job queues (job_queue_take,
//    by compare-and-swap where libvpx takes job_mutex) and each row waiting on
//    the row above (row_mt_sync_read and row_mt_sync_write, on cur_col);
//  - pack_hook, this file's: vp9_pack_bitstream on a helper thread of the
//    encoder's own, while the calling thread runs the loop filter on the
//    workers the pack doesn't use (pack_bitstream below). libvpx filters the
//    frame and then packs it; the two share nothing either one writes (the
//    pack reads the modes and tokens, the filter the reconstruction and the
//    modes), so the frames are the same.
//
// A worker's thread starts the first time it launches a threaded job and stops
// at end(). An exception in a job (vpx_internal_error) is thrown again on the
// thread that syncs the worker.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 29 Nov 2026  Claude          Per superblock loop filter sync, pack/loop filter overlap.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace SIPSorcery.VP9;

internal static unsafe class worker_threads
{
    /// <summary>A worker thread's stack: the tile code keeps large buffers on the stack.</summary>
    private const int STACK_SIZE = 8 << 20;

    private static int s_liveThreads;

    /// <summary>Worker threads started and not yet ended, for the tests' leak checks.</summary>
    internal static int live_threads => Volatile.Read(ref s_liveThreads);

    /// <summary>The thread behind a worker, running one job at a time.</summary>
    private sealed class WorkerThread
    {
        private readonly object _gate = new object();
        private readonly Thread _thread;
        private VPxWorker* _job;
        private bool _busy;
        private bool _quit;
        private ExceptionDispatchInfo _error;

        public WorkerThread()
        {
            _thread = new Thread(Run, STACK_SIZE) { IsBackground = true, Name = "vpx worker" };
            _thread.Start();
            Interlocked.Increment(ref s_liveThreads);
        }

        /// <summary>
        /// Starts a job, after the last one has finished if it is still running (as libvpx's
        /// change_state waits): a job nobody synced, when another worker's error was thrown first.
        /// </summary>
        public void Launch(VPxWorker* worker)
        {
            lock (_gate)
            {
                while (_busy)
                {
                    Monitor.Wait(_gate);
                }
                _error = null;
                _job = worker;
                _busy = true;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>Waits for the job, throwing its exception if it threw one.</summary>
        public void Sync()
        {
            ExceptionDispatchInfo error;
            lock (_gate)
            {
                while (_busy)
                {
                    Monitor.Wait(_gate);
                }
                error = _error;
                _error = null;
            }
            error?.Throw();
        }

        /// <summary>Lets a running job finish and stops the thread.</summary>
        public void Stop()
        {
            lock (_gate)
            {
                _quit = true;
                Monitor.PulseAll(_gate);
            }
            _thread.Join();
            Interlocked.Decrement(ref s_liveThreads);
        }

        private void Run()
        {
            while (true)
            {
                VPxWorker* job;
                lock (_gate)
                {
                    while (!_busy && !_quit)
                    {
                        Monitor.Wait(_gate);
                    }
                    if (!_busy)
                    {
                        return;
                    }
                    job = _job;
                }
                ExceptionDispatchInfo error = null;
                try
                {
                    execute(job);
                }
                catch (Exception e)
                {
                    job->had_error = 1;
                    error = ExceptionDispatchInfo.Capture(e);
                }
                lock (_gate)
                {
                    _error = error;
                    _busy = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    // The hooks whose jobs run on their workers' threads (see the file header).
    // &method is the method's stable entry point, the same address wherever the
    // hook is taken (libvpx compares its function pointers the same way).
    private static readonly nint s_encWorkerHook = (nint)(VPxWorkerHook)(&vp9_ethread.enc_worker_hook);
    private static readonly nint s_encRowMtWorkerHook = (nint)(VPxWorkerHook)(&vp9_ethread.enc_row_mt_worker_hook);
    private static readonly nint s_encodeTileWorker = (nint)(VPxWorkerHook)(&vp9_bitstream.encode_tile_worker);
    private static readonly nint s_loopFilterRowWorker = (nint)(VPxWorkerHook)(&vp9_thread_common.loop_filter_row_worker);
    private static readonly nint s_loopFilterWorker = (nint)(VPxWorkerHook)(&vp9_loopfilter.vp9_loop_filter_worker);
    private static readonly nint s_tileWorkerHook = (nint)(VPxWorkerHook)(&vp9_decodeframe.tile_worker_hook);
    private static readonly nint s_packHook = (nint)(VPxWorkerHook)(&pack_hook);

#if NETSTANDARD2_1
    // Mono, the runtime that loads the netstandard2.1 build (Unity's), gives &method a jump
    // trampoline until the method is compiled and its code once it is, and each call site keeps
    // the address it got when the site itself was compiled. So a worker's hook can come with
    // either address: matching only the ones above, a hook taken after its method had run went
    // unrecognised, ran on the launching thread, and the loop filter's rows waited for each
    // other forever. The addresses above were taken when this class was first used, as the
    // encoder or decoder started; these are the compiled code (GetFunctionPointer compiles it).
    private static readonly (nint code, nint hook)[] s_hookCode =
    {
        (Code(typeof(vp9_ethread), nameof(vp9_ethread.enc_worker_hook)), s_encWorkerHook),
        (Code(typeof(vp9_ethread), nameof(vp9_ethread.enc_row_mt_worker_hook)), s_encRowMtWorkerHook),
        (Code(typeof(vp9_bitstream), nameof(vp9_bitstream.encode_tile_worker)), s_encodeTileWorker),
        (Code(typeof(vp9_thread_common), nameof(vp9_thread_common.loop_filter_row_worker)), s_loopFilterRowWorker),
        (Code(typeof(vp9_loopfilter), nameof(vp9_loopfilter.vp9_loop_filter_worker)), s_loopFilterWorker),
        (Code(typeof(vp9_decodeframe), nameof(vp9_decodeframe.tile_worker_hook)), s_tileWorkerHook),
        (Code(typeof(worker_threads), nameof(pack_hook)), s_packHook),
    };

    private static nint Code(Type type, string name) =>
        type.GetMethod(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic).MethodHandle.GetFunctionPointer();

    /// <summary>The hook's address as the statics above have it.</summary>
    private static nint Canonical(nint h)
    {
        foreach (var (code, hook) in s_hookCode)
        {
            if (h == code)
            {
                return hook;
            }
        }
        return h;
    }
#endif

    private static bool Threaded(VPxWorker* worker)
    {
        nint h = (nint)worker->hook;
#if NETSTANDARD2_1
        h = Canonical(h);
#endif
        if (h == s_tileWorkerHook)
        {
            // With lpf_mt_opt the tile workers also share out the loop filter's
            // rows (vp9_set_row, get_next_row), which libvpx locks.
            return ((VP9Decoder*)worker->data2)->lpf_mt_opt == 0;
        }
        return h == s_encWorkerHook || h == s_encRowMtWorkerHook || h == s_encodeTileWorker || h == s_loopFilterRowWorker
            || h == s_loopFilterWorker || h == s_packHook;
    }

    private static WorkerThread ThreadOf(VPxWorker* worker) =>
        worker->impl_ == null ? null : (WorkerThread)GCHandle.FromIntPtr((nint)worker->impl_).Target;

    /// <summary>The interface vpx_get_worker_interface() returns.</summary>
    internal static VPxWorkerInterface make_interface() =>
        new VPxWorkerInterface { init = &init, reset = &reset, sync = &sync, launch = &launch, execute = &execute, end = &end };

    private static void init(VPxWorker* worker)
    {
        memset(worker, 0, sizeof(VPxWorker));
        worker->status_ = VPX_WORKER_STATUS_NOT_OK;
    }

    private static int sync(VPxWorker* worker)
    {
        if (worker->status_ == VPX_WORKER_STATUS_WORKING)
        {
            worker->status_ = VPX_WORKER_STATUS_OK;
            ThreadOf(worker).Sync();
        }
        return worker->had_error == 0 ? 1 : 0;
    }

    private static int reset(VPxWorker* worker)
    {
        int ok = 1;
        worker->had_error = 0;
        if (worker->status_ < VPX_WORKER_STATUS_OK)
        {
            worker->status_ = VPX_WORKER_STATUS_OK;
        }
        else if (worker->status_ > VPX_WORKER_STATUS_OK)
        {
            ok = sync(worker);
        }
        return ok;
    }

    private static void execute(VPxWorker* worker)
    {
        if (worker->hook != null)
        {
            worker->had_error |= worker->hook(worker->data1, worker->data2) == 0 ? 1 : 0;
        }
    }

    private static void launch(VPxWorker* worker)
    {
        if (!Threaded(worker))
        {
            execute(worker);
            return;
        }
        WorkerThread thread = ThreadOf(worker);
        if (thread == null)
        {
            thread = new WorkerThread();
            worker->impl_ = (VPxWorkerImpl*)GCHandle.ToIntPtr(GCHandle.Alloc(thread));
        }
        worker->status_ = VPX_WORKER_STATUS_WORKING;
        thread.Launch(worker);
    }

    private static void end(VPxWorker* worker)
    {
        WorkerThread thread = ThreadOf(worker);
        if (thread != null)
        {
            thread.Stop();
            GCHandle.FromIntPtr((nint)worker->impl_).Free();
            worker->impl_ = null;
        }
        worker->status_ = VPX_WORKER_STATUS_NOT_OK;
    }

    // ---- waiting on a row's progress ----

    /// <summary>A place to sleep while a row catches up, shared by the counters that hash to it.</summary>
    private sealed class Lot
    {
        public int Waiters;
    }

    private static readonly Lot[] s_lots = Enumerable.Range(0, 64).Select(_ => new Lot()).ToArray();

    private static Lot LotOf(int* counter) => s_lots[(int)((uint)((nuint)counter >> 2) * 0x9E3779B1u >> 26)];

    /// <summary>
    /// Waits until a row's progress counter reaches <paramref name="target"/> (libvpx waits on a
    /// condition variable under the row's mutex): pauses once, then sleeps until
    /// <see cref="Publish"/> wakes it, so a thread with nothing to do doesn't keep a core busy.
    /// Measured at 1080p with 8 and 16 threads, spinning for longer (5 or 50 microseconds) saved
    /// no time and cost CPU.
    /// </summary>
    private static void WaitFor(int* counter, int target)
    {
        if (Volatile.Read(ref *counter) >= target)
        {
            return;
        }
        Thread.SpinWait(8);
        if (Volatile.Read(ref *counter) >= target)
        {
            return;
        }

        Lot lot = LotOf(counter);
        lock (lot)
        {
            // A full fence before the counter is read again, against Publish's after it is written:
            // either this sees the new value or Publish sees the waiter.
            Interlocked.Increment(ref lot.Waiters);
            while (Volatile.Read(ref *counter) < target)
            {
                Monitor.Wait(lot);
            }
            Interlocked.Decrement(ref lot.Waiters);
        }
    }

    /// <summary>Sets a row's progress counter and wakes the rows sleeping on it.</summary>
    private static void Publish(int* counter, int value)
    {
        Interlocked.Exchange(ref *counter, value);
        Lot lot = LotOf(counter);
        if (Volatile.Read(ref lot.Waiters) != 0)
        {
            lock (lot)
            {
                Monitor.PulseAll(lot);
            }
        }
    }

    // ---- vp9_ethread.c's vp9_row_mt_sync_read and _write, vp9_multi_thread.c's job queue ----

    /// <summary>Waits until the row above has encoded superblock column c (libvpx: c > cur_col - nsync + 1).</summary>
    internal static void row_mt_sync_read(VP9RowMTSync* row_mt_sync, int r, int c)
    {
        int nsync = row_mt_sync->sync_range;
        if (r != 0 && (c & (nsync - 1)) == 0)
        {
            WaitFor(&row_mt_sync->cur_col[r - 1], c + nsync - 1);
        }
    }

    /// <summary>Publishes how far row r has encoded (every nsync columns, and at its end).</summary>
    internal static void row_mt_sync_write(VP9RowMTSync* row_mt_sync, int r, int c, int cols)
    {
        int nsync = row_mt_sync->sync_range;
        int cur;
        bool sig = true;
        if (c < cols - 1)
        {
            cur = c;
            if (c % nsync != nsync - 1)
            {
                sig = false;
            }
        }
        else
        {
            cur = cols + nsync;
        }
        if (sig)
        {
            Publish(&row_mt_sync->cur_col[r], cur);
        }
    }

    /// <summary>
    /// Takes the next job off a tile's queue, or null when it is empty (vp9_enc_grp_get_next_job
    /// under job_mutex). The queue is built before the workers start and only taken from while
    /// they run, so taking a node by compare-and-swap is safe.
    /// </summary>
    internal static void* job_queue_take(JobQueueHandle* hdl)
    {
        nint* head = (nint*)&hdl->next;
        while (true)
        {
            nint next = Volatile.Read(ref *head);
            if (next == 0)
            {
                return null;
            }
            nint after = (nint)((JobQueue*)next)->next;
            if (Interlocked.CompareExchange(ref *head, after, next) == next)
            {
                Interlocked.Increment(ref hdl->num_jobs_acquired);
                return (void*)next;
            }
        }
    }

    /// <summary>How many jobs have been taken off a tile's queue (vp9_get_job_queue_status).</summary>
    internal static int job_queue_taken(JobQueueHandle* hdl) => Volatile.Read(ref hdl->num_jobs_acquired);

    // ---- vp9_thread_common.c's sync_read and sync_write ----

    // libvpx publishes and waits every sync_range superblocks (1 to 8, by the frame's width) to
    // keep its mutexes off the path. Publishing is an interlocked store here, so these do it
    // every superblock, as libvpx does below 640 pixels wide: a row goes on as soon as the row
    // above is a superblock ahead, so more rows filter at once. The filtering is the same.

    /// <summary>Waits until the row above has filtered superblock column c + 1.</summary>
    internal static void lf_sync_read(VP9LfSync* lf_sync, int r, int c)
    {
        if (r != 0)
        {
            WaitFor(&lf_sync->cur_sb_col[r - 1], c + 1);
        }
    }

    /// <summary>Publishes how far row r has filtered.</summary>
    internal static void lf_sync_write(VP9LfSync* lf_sync, int r, int c, int sb_cols) =>
        Publish(&lf_sync->cur_sb_col[r], c < sb_cols - 1 ? c : sb_cols + 1);

    // ---- packing the bitstream while the loop filter runs ----
    //
    // vp9_encoder.c filters the frame (loopfilter_frame) and then packs the bitstream
    // (vp9_pack_bitstream), each on some of the workers: the pack on a worker a tile column
    // (encode_tiles_mt), the filter on a worker a superblock row. Neither reads what the other
    // writes (the pack reads the modes, tokens and the picked filter level; the filter reads the
    // modes and writes the frame's pixels and its own masks), so with workers to spare the
    // filtering waits for pack_bitstream (defer_loop_filter), which runs the pack on a helper
    // thread with the tile workers and the filter here with the others. The stream and the
    // frame are the same as one after the other.

    [StructLayout(LayoutKind.Sequential)]
    private struct PackArgs
    {
        public uint8_t* dest;
        public size_t dest_size;
        public size_t* size;
    }

    /// <summary>Each encoder's helper: a worker whose data2 is the PackArgs after it.</summary>
    private static readonly Dictionary<nint, nint> s_packHelpers = new();

    /// <summary>
    /// The encoder whose loop filter waits for pack_bitstream, on this thread: set by
    /// defer_loop_filter and taken by the pack_bitstream after it, with only
    /// save_coding_context's copies between them.
    /// </summary>
    [ThreadStatic]
    private static nint t_deferred;

    [ThreadStatic]
    private static nint t_deferredXd;

    /// <summary>The workers encode_tiles_mt packs the tiles on (it runs under these conditions).</summary>
    private static int PackWorkers(VP9_COMP* cpi)
    {
        VP9_COMMON* cm = &cpi->common;
        int tile_cols = 1 << cm->log2_tile_cols;
        return cpi->oxcf.mode == REALTIME && cpi->num_workers > 1 && cm->log2_tile_rows == 0 && tile_cols > 1 ? tile_cols : 0;
    }

    /// <summary>
    /// loopfilter_frame, once it has picked the filter level: 1 leaves the filtering (and the
    /// border extension after it) to pack_bitstream, when there are at least as many workers
    /// for the filter as the pack takes (fewer would make the filter the longer by far).
    /// </summary>
    internal static int defer_loop_filter(VP9_COMP* cpi, MACROBLOCKD* xd)
    {
        int pack = PackWorkers(cpi);
        if (cpi->num_workers < 2 || cpi->num_workers - pack < Math.Max(2, pack))
        {
            return 0;
        }
        t_deferred = (nint)cpi;
        t_deferredXd = (nint)xd;
        return 1;
    }

    /// <summary>vp9_pack_bitstream, and the filtering loopfilter_frame left to it, at once.</summary>
    internal static void pack_bitstream(VP9_COMP* cpi, uint8_t* dest, size_t dest_size, size_t* size)
    {
        if (t_deferred != (nint)cpi)
        {
            vp9_pack_bitstream(cpi, dest, dest_size, size);
            return;
        }
        MACROBLOCKD* xd = (MACROBLOCKD*)t_deferredXd;
        t_deferred = 0;
        t_deferredXd = 0;

        VPxWorker* helper = PackHelper(cpi);
        PackArgs* args = (PackArgs*)helper->data2;
        args->dest = dest;
        args->dest_size = dest_size;
        args->size = size;
        helper->hook = (VPxWorkerHook)(&pack_hook);
        helper->data1 = cpi;
        helper->had_error = 0;
        launch(helper);
        try
        {
            // loopfilter_frame's filtering, on the workers after the pack's.
            VP9_COMMON* cm = &cpi->common;
            int pack = PackWorkers(cpi);
            vp9_build_mask_frame(cm, cm->lf.filter_level, 0);
            vp9_loop_filter_frame_mt(cm->frame_to_show, cm, (macroblockd_plane*)&(xd->plane), cm->lf.filter_level, 0, 0,
                cpi->workers + pack, cpi->num_workers - pack, &cpi->lf_row_sync);
            vpx_extend_frame_inner_borders_c(cm->frame_to_show);
        }
        finally
        {
            // Throws the pack's exception, if it threw one.
            sync(helper);
        }
    }

    private static int pack_hook(void* data1, void* data2)
    {
        PackArgs* a = (PackArgs*)data2;
        vp9_pack_bitstream((VP9_COMP*)data1, a->dest, a->dest_size, a->size);
        return 1;
    }

    private static VPxWorker* PackHelper(VP9_COMP* cpi)
    {
        lock (s_packHelpers)
        {
            if (!s_packHelpers.TryGetValue((nint)cpi, out nint w))
            {
                VPxWorker* worker = (VPxWorker*)NativeMemory.AllocZeroed((nuint)(sizeof(VPxWorker) + sizeof(PackArgs)));
                init(worker);
                worker->data2 = worker + 1;
                w = (nint)worker;
                s_packHelpers.Add((nint)cpi, w);
            }
            return (VPxWorker*)w;
        }
    }

    /// <summary>vp9_remove_compressor: stops the encoder's helper thread, if it has one.</summary>
    internal static void release(VP9_COMP* cpi)
    {
        nint w;
        lock (s_packHelpers)
        {
            if (!s_packHelpers.Remove((nint)cpi, out w))
            {
                return;
            }
        }
        VPxWorker* worker = (VPxWorker*)w;
        end(worker);
        NativeMemory.Free(worker);
    }
}
