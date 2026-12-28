//-----------------------------------------------------------------------------
// Filename: threading.cs
//
// Description: The pthread calls libaom's threads use, on .NET's threads and monitors.
//
// A pthread_mutex_t holds a GCHandle to the object whose monitor it is. A condition
// variable is waited on with a mutex, and in libaom always the same one, so it holds the
// mutex it was last waited on with: signalling it pulses that mutex's monitor. A signal
// wakes every waiter of the mutex (two conditions can share one), and each looks at its
// own condition again, as it has to with pthreads, whose waits can wake spuriously.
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

#nullable disable

using System.Threading;

namespace SIPSorcery.AV1;

internal struct pthread_t
{
    public nint handle;
}

internal struct pthread_mutex_t
{
    public nint handle;
}

internal unsafe struct pthread_cond_t
{
    public nint mutex;   // the handle of the mutex it was waited on with, 0 before any wait
}

internal static unsafe class threading
{
    /// <summary>The stack of a decoder thread. The largest frames, of the inter predictors, are about 100 KB.</summary>
    private const int STACK_SIZE = 2 * 1024 * 1024;

    public static int pthread_create(pthread_t* thread, void* attr, delegate*<void*, void*> start, void* arg)
    {
        nint fn = (nint)start, a = (nint)arg;
        var t = new Thread(() => ((delegate*<void*, void*>)fn)((void*)a), STACK_SIZE)
        {
            IsBackground = true,
            Name = "AV1 decoder",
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
        ((Thread)h.Target).Join();
        h.Free();
        return 0;
    }

    private static object Lock(nint handle) => GCHandle.FromIntPtr(handle).Target;

    public static int pthread_mutex_init(pthread_mutex_t* mutex, void* attr)
    {
        mutex->handle = GCHandle.ToIntPtr(GCHandle.Alloc(new object()));
        return 0;
    }

    public static int pthread_mutex_destroy(pthread_mutex_t* mutex)
    {
        if (mutex->handle != 0)
        {
            GCHandle.FromIntPtr(mutex->handle).Free();
            mutex->handle = 0;
        }
        return 0;
    }

    public static int pthread_mutex_lock(pthread_mutex_t* mutex)
    {
        Monitor.Enter(Lock(mutex->handle));
        return 0;
    }

    public static int pthread_mutex_unlock(pthread_mutex_t* mutex)
    {
        Monitor.Exit(Lock(mutex->handle));
        return 0;
    }

    public static int pthread_cond_init(pthread_cond_t* cond, void* attr)
    {
        cond->mutex = 0;
        return 0;
    }

    public static int pthread_cond_destroy(pthread_cond_t* cond) => 0;

    public static int pthread_cond_wait(pthread_cond_t* cond, pthread_mutex_t* mutex)
    {
        Volatile.Write(ref cond->mutex, mutex->handle);
        Monitor.Wait(Lock(mutex->handle));
        return 0;
    }

    public static int pthread_cond_signal(pthread_cond_t* cond) => pthread_cond_broadcast(cond);

    public static int pthread_cond_broadcast(pthread_cond_t* cond)
    {
        nint mutex = Volatile.Read(ref cond->mutex);
        if (mutex != 0)
        {
            object m = Lock(mutex);
            lock (m)   // Usually held already.
            {
                Monitor.PulseAll(m);
            }
        }
        return 0;
    }
}
