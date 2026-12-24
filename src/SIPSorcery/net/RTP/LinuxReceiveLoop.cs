//-----------------------------------------------------------------------------
// Filename: LinuxReceiveLoop.cs
//
// Description: A thread that receives the datagrams of many UDP sockets.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#if NET8_0_OR_GREATER

using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace SIPSorcery.Net;

/// <summary>
/// Waits on epoll for the sockets of many receivers and reads each datagram where it waits. A receive through the
/// runtime instead wakes the runtime's own epoll thread and then one of the thread pool for each datagram, and the
/// first of them also for each datagram sent, which costs more than everything else done with an audio packet.
/// </summary>
internal sealed class LinuxReceiveLoop
{
    private const int EPOLL_CTL_ADD = 1;
    private const int EPOLL_CTL_DEL = 2;
    private const int EPOLL_CLOEXEC = 0x80000;
    private const uint EPOLLIN = 1;
    private const int MAX_EVENTS = 256;

    // struct epoll_event is a 32 bit mask and a 64 bit value, with no padding between them on x86 and x64.
    private static readonly int s_eventDataOffset = RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.X86 ? 4 : 8;
    private static readonly int s_eventSize = s_eventDataOffset + sizeof(long);

    private static readonly ILogger logger = LogFactory.CreateLogger<LinuxReceiveLoop>();
    private static readonly object s_lock = new object();
    private static LinuxReceiveLoop[] s_loops = [];
    private static uint s_nextLoop;

    private readonly SafeFileHandle _epoll;

    // The kernel hands back the ID a socket was added with. A file descriptor wouldn't do, as the number of a closed
    // one goes to the next socket opened, which an event already read could then be taken for.
    private readonly ConcurrentDictionary<long, UdpReceiver> _receivers = new ConcurrentDictionary<long, UdpReceiver>();
    private long _lastID;

    private LinuxReceiveLoop(int index)
    {
        _epoll = epoll_create1(EPOLL_CLOEXEC);
        if (_epoll.IsInvalid)
        {
            throw new Win32Exception();
        }

        new Thread(Run) { IsBackground = true, Name = $"rtp-recv-{index}" }.Start();
    }

    /// <summary>
    /// Gets the loop for a new channel, taking turns between as many as asked for.
    /// </summary>
    /// <returns>Null if none were asked for or this isn't Linux.</returns>
    public static LinuxReceiveLoop Next(int loopCount)
    {
        if (loopCount <= 0 || !OperatingSystem.IsLinux())
        {
            return null;
        }

        lock (s_lock)
        {
            // Unsigned, so that the turns go on round once the count wraps.
            int index = (int)(s_nextLoop++ % (uint)loopCount);
            if (index >= s_loops.Length)
            {
                s_loops = [.. s_loops, new LinuxReceiveLoop(s_loops.Length)];
                index = s_loops.Length - 1;
            }
            return s_loops[index];
        }
    }

    /// <summary>
    /// Starts calling <see cref="UdpReceiver.ReceiveWaiting"/> whenever the socket has a datagram.
    /// </summary>
    public void Add(Socket socket, UdpReceiver receiver)
    {
        long id = Interlocked.Increment(ref _lastID);
        receiver.ReceiveLoopID = id; // Before the first call, which may need it.
        _receivers[id] = receiver;

        byte[] epollEvent = new byte[s_eventSize];
        MemoryMarshal.Write(epollEvent, EPOLLIN);
        MemoryMarshal.Write(epollEvent.AsSpan(s_eventDataOffset), id);

        bool isAdded = false;
        try
        {
            isAdded = epoll_ctl(_epoll, EPOLL_CTL_ADD, socket.SafeHandle, epollEvent) == 0;
            if (!isAdded)
            {
                throw new Win32Exception();
            }
        }
        finally
        {
            // Also when the socket is already closed, for which the call throws.
            if (!isAdded)
            {
                _receivers.TryRemove(id, out _);
            }
        }
    }

    /// <summary>
    /// Stops the calls for a receiver, except for one that has already started. Has to be called before the socket is
    /// closed. The kernel forgets a closed socket by itself, but if the thread is in epoll_wait and looking at that
    /// socket just then, its port stays in use until the thread next wakes up, for a datagram on another socket.
    /// </summary>
    public void Remove(UdpReceiver receiver, Socket socket)
    {
        if (_receivers.TryRemove(receiver.ReceiveLoopID, out _))
        {
            try
            {
                epoll_ctl(_epoll, EPOLL_CTL_DEL, socket.SafeHandle, new byte[s_eventSize]);
            }
            catch (ObjectDisposedException)
            {
                // Closed without closing the receiver.
            }
        }
    }

    private void Run()
    {
        byte[] events = new byte[MAX_EVENTS * s_eventSize];
        byte[] buffer = new byte[UdpReceiver.RECEIVE_BUFFER_SIZE];

        while (true)
        {
            int count = epoll_wait(_epoll, events, MAX_EVENTS, Timeout.Infinite);

            // A failure is a signal that arrived during the wait (EINTR). Nothing else can make this one fail.
            for (int i = 0; i < count; i++)
            {
                long id = MemoryMarshal.Read<long>(events.AsSpan(i * s_eventSize + s_eventDataOffset));
                if (_receivers.TryGetValue(id, out var receiver))
                {
                    try
                    {
                        // Reads one datagram. If there are more the next wait returns at once, with the other
                        // sockets that have one by then, so none of them can hold up the rest.
                        receiver.ReceiveWaiting(buffer);
                    }
                    catch (Exception excp)
                    {
                        logger.LogError(excp, "Exception LinuxReceiveLoop. {ErrorMessage}", excp.Message);
                    }
                }
            }
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern SafeFileHandle epoll_create1(int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int epoll_ctl(SafeFileHandle epoll, int operation, SafeSocketHandle socket, byte[] epollEvent);

    [DllImport("libc")]
    private static extern int epoll_wait(SafeFileHandle epoll, [Out] byte[] events, int maxEvents, int timeout);
}

#endif
