//-----------------------------------------------------------------------------
// Filename: threading.cs
//
// Description: What libvpx's vpx_util/vpx_atomics.h, vpx_util/vpx_pthread.h and
// vp8/common/threading.h give the VP8 encoder, on .NET's threads: the atomic
// int, pthread_create and pthread_join, the vp8_sem_ calls and the spin wait on
// the macroblock row above. The C names are kept so the call sites stay as in C.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Threading;

namespace SIPSorcery.VP8;

internal struct vpx_atomic_int
{
    public int value;
}

/// <summary>A GCHandle to a <see cref="Thread"/>, so it can sit in the native structs.</summary>
internal struct pthread_t
{
    public nint handle;
}

/// <summary>A GCHandle to a <see cref="SemaphoreSlim"/>.</summary>
internal struct vp8_sem_t
{
    public nint handle;
}

internal static unsafe class threading
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void vpx_atomic_init(vpx_atomic_int* atomic, int value) => atomic->value = value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void vpx_atomic_store_release(vpx_atomic_int* atomic, int value) => Volatile.Write(ref atomic->value, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int vpx_atomic_load_acquire(vpx_atomic_int* atomic) => Volatile.Read(ref atomic->value);

    public static int pthread_create(pthread_t* thread, void* attr, delegate*<void*, void*> start, void* arg)
    {
        nint fn = (nint)start, a = (nint)arg;
        var t = new Thread(() => ((delegate*<void*, void*>)fn)((void*)a), 2 * 1024 * 1024)
        {
            IsBackground = true,
            Name = "VP8 encoder",
        };
        try
        {
            t.Start();
        }
        catch (OutOfMemoryException)
        {
            return 1;   // No thread to be had: the C's EAGAIN.
        }
        thread->handle = GCHandle.ToIntPtr(GCHandle.Alloc(t));
        return 0;
    }

    public static int pthread_join(pthread_t thread, void** value)
    {
        GCHandle h = GCHandle.FromIntPtr(thread.handle);
        ((Thread)h.Target!).Join();
        h.Free();
        return 0;
    }

    public static int vp8_sem_init(vp8_sem_t* sem, int pshared, int value)
    {
        sem->handle = GCHandle.ToIntPtr(GCHandle.Alloc(new SemaphoreSlim(value)));
        return 0;
    }

    private static SemaphoreSlim Sem(vp8_sem_t* sem) => (SemaphoreSlim)GCHandle.FromIntPtr(sem->handle).Target!;

    public static int vp8_sem_wait(vp8_sem_t* sem)
    {
        Sem(sem).Wait();
        return 0;
    }

    public static int vp8_sem_post(vp8_sem_t* sem)
    {
        Sem(sem).Release();
        return 0;
    }

    public static int vp8_sem_destroy(vp8_sem_t* sem)
    {
        if (sem->handle != 0)
        {
            Sem(sem).Dispose();
            GCHandle.FromIntPtr(sem->handle).Free();
            sem->handle = 0;
        }
        return 0;
    }

    /// <summary>Waits until the row above is nsync macroblocks ahead of this one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void vp8_atomic_spin_wait(int mb_col, vpx_atomic_int* last_row_current_mb_col, int nsync)
    {
        if (mb_col > vpx_atomic_load_acquire(last_row_current_mb_col) - nsync)
        {
            Spin(mb_col, last_row_current_mb_col, nsync);
        }
    }

    private static void Spin(int mb_col, vpx_atomic_int* last_row_current_mb_col, int nsync)
    {
        var spin = new SpinWait();
        while (mb_col > vpx_atomic_load_acquire(last_row_current_mb_col) - nsync)
        {
            spin.SpinOnce(-1);   // Yields when it has to, but never sleeps a whole timer tick.
        }
    }
}
