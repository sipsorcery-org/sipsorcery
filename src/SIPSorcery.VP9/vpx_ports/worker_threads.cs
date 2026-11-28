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
//    mutexes). Run one after another instead, a worker would filter its rows
//    before the rows above them, so these always get their threads;
//  - vp9_decodeframe.c's tile_worker_hook: the decoder's tile columns (each
//    worker has its own TileWorkerData), unless lpf_mt_opt has the workers
//    share the loop filter's rows too;
//  - vp9_loopfilter.c's vp9_loop_filter_worker: the single tile column
//    decoder's loop filter, a superblock row behind the rows being decoded.
// Row based multi-threading's jobs (taken from queues it does not lock here)
// stay on the launching thread.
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
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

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
    private static readonly nint s_encodeTileWorker = (nint)(VPxWorkerHook)(&vp9_bitstream.encode_tile_worker);
    private static readonly nint s_loopFilterRowWorker = (nint)(VPxWorkerHook)(&vp9_thread_common.loop_filter_row_worker);
    private static readonly nint s_loopFilterWorker = (nint)(VPxWorkerHook)(&vp9_loopfilter.vp9_loop_filter_worker);
    private static readonly nint s_tileWorkerHook = (nint)(VPxWorkerHook)(&vp9_decodeframe.tile_worker_hook);

    private static bool Threaded(VPxWorker* worker)
    {
        nint h = (nint)worker->hook;
        if (h == s_tileWorkerHook)
        {
            // With lpf_mt_opt the tile workers also share out the loop filter's
            // rows (vp9_set_row, get_next_row), which libvpx locks.
            return ((VP9Decoder*)worker->data2)->lpf_mt_opt == 0;
        }
        return h == s_encWorkerHook || h == s_encodeTileWorker || h == s_loopFilterRowWorker || h == s_loopFilterWorker;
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

    // ---- vp9_thread_common.c's sync_read and sync_write ----

    /// <summary>Waits until the row above has filtered far enough ahead of superblock column c.</summary>
    internal static void lf_sync_read(VP9LfSync* lf_sync, int r, int c)
    {
        int nsync = lf_sync->sync_range;
        if (r != 0 && (c & (nsync - 1)) == 0)
        {
            int* cur = &lf_sync->cur_sb_col[r - 1];
            SpinWait spin = default;
            while (c > Volatile.Read(ref *cur) - nsync)
            {
                spin.SpinOnce(-1);
            }
        }
    }

    /// <summary>Publishes how far row r has filtered (every nsync columns, and at its end).</summary>
    internal static void lf_sync_write(VP9LfSync* lf_sync, int r, int c, int sb_cols)
    {
        int nsync = lf_sync->sync_range;
        int cur;
        bool sig = true;
        if (c < sb_cols - 1)
        {
            cur = c;
            if (c % nsync != 0)
            {
                sig = false;
            }
        }
        else
        {
            cur = sb_cols + nsync;
        }
        if (sig)
        {
            Volatile.Write(ref lf_sync->cur_sb_col[r], cur);
        }
    }
}
