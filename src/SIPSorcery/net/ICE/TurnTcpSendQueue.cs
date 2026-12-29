//-----------------------------------------------------------------------------
// Filename: TurnTcpSendQueue.cs
//
// Description: The send side of a TURN client's TCP or TLS connection to its
// server. Holds at most a short time's worth of RTP: when the connection can't
// keep up, the oldest RTP is dropped rather than queued to arrive seconds late.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 13 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// Sends a TURN client's messages over its TCP or TLS connection to the TURN server: TURN requests,
/// and the ICE checks, DTLS, RTCP and RTP relayed to the peer in Send indications or ChannelData.
/// </summary>
/// <remarks>
/// <para>
/// TCP turns a stall on the path into delay. Over UDP, media sent while the path is stalled is lost;
/// over TCP it waits, in the kernel's send buffer and in whatever sends the application has started,
/// and arrives late, in a burst. With nothing to bound it, a phone on 5G queued seconds of audio
/// (gaps of up to 2.2 s, then a burst) and measured an RTCP round trip of 16 s.
/// </para>
/// <para>
/// So a frame waits here rather than in the kernel. One thread writes, a frame at a time, and only
/// once the socket can take more: with the kernel's unsent data kept small (TCP_NOTSENT_LOWAT, or a
/// small send buffer where there's no such option, see <see cref="IceServerConnections"/>), a socket that
/// polls writable has little unsent. RTP that has waited here longer than the delay this queue was
/// made with is dropped, oldest first, as is the oldest RTP when RTP takes more than the queue's byte
/// limit. Everything else, STUN, TURN requests, DTLS and RTCP, is never dropped, and every frame
/// that is sent goes in the order it was queued.
/// </para>
/// </remarks>
internal sealed class TurnTcpSendQueue : IDisposable
{
    /// <summary>
    /// The connection a queue writes to.
    /// </summary>
    internal interface ITarget
    {
        /// <summary>
        /// Waits for the connection to be able to take more data.
        /// </summary>
        /// <param name="timeoutMilliseconds">How long to wait.</param>
        /// <returns>True if it can take more.</returns>
        bool WaitWritable(int timeoutMilliseconds);

        /// <summary>
        /// Writes a whole frame, returning once the connection has taken it.
        /// </summary>
        void Write(ReadOnlyMemory<byte> frame);
    }

    /// <summary>
    /// How long the writer waits for the connection before looking again for RTP that has waited too
    /// long. It wakes sooner whenever the connection can take more.
    /// </summary>
    private const int WRITABLE_WAIT_MILLISECONDS = 20;

    /// <summary>
    /// How often, while RTP is being dropped, the drops are logged.
    /// </summary>
    private const int DROP_LOG_INTERVAL_MILLISECONDS = 5000;

    private static readonly ILogger logger = LogFactory.CreateLogger<TurnTcpSendQueue>();

    private sealed class Entry
    {
        public readonly ReadOnlyMemory<byte> Frame;
        public readonly IDisposable Owner;
        public readonly bool IsMedia;
        public readonly long QueuedAt;

        public Entry(ReadOnlyMemory<byte> frame, IDisposable owner, bool isMedia, long queuedAt)
        {
            Frame = frame;
            Owner = owner;
            IsMedia = isMedia;
            QueuedAt = queuedAt;
        }
    }

    private readonly object _lock = new object();
    private readonly LinkedList<Entry> _queue = new LinkedList<Entry>();
    private readonly ITarget _target;
    private readonly string _name;
    private readonly long _maxMediaDelayMilliseconds;
    private readonly int _maxMediaBytes;
    private readonly Func<long> _nowMilliseconds;
    private readonly Func<bool> _connect;
    private readonly Thread _writer;

    private bool _disposed;
    private int _queuedBytes;
    private int _queuedMediaBytes;
    private long _mediaPacketsDropped;
    private long _mediaBytesDropped;

    // Drops since they were last logged, and when that was. Guarded by _lock.
    private long _unloggedDrops;
    private long _unloggedDropBytes;
    private long _dropsLoggedAt;
    private bool _dropping;

    // Write failures since the last write that succeeded, logged once a run. Written by the writer only.
    private int _writeFailures;

    /// <summary>
    /// Creates a queue for a connection.
    /// </summary>
    /// <param name="name">What the connection is, for the log, such as the TURN server's URI.</param>
    /// <param name="target">The connection.</param>
    /// <param name="maxMediaDelayMilliseconds">How long RTP can wait here before it's dropped.</param>
    /// <param name="maxMediaBytes">The most RTP, in bytes, that can wait here.</param>
    /// <param name="startWriter">False to leave the frames to <see cref="WriteNext"/>, for tests.</param>
    /// <param name="nowMilliseconds">The clock, for tests. A monotonic one by default.</param>
    /// <param name="connect">Makes the connection, run by the writer thread before it writes anything, or
    /// null if it's made already. If it returns false the queue is disposed of.</param>
    public TurnTcpSendQueue(
        string name,
        ITarget target,
        int maxMediaDelayMilliseconds,
        int maxMediaBytes,
        bool startWriter = true,
        Func<long> nowMilliseconds = null,
        Func<bool> connect = null)
    {
        _name = name;
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _maxMediaDelayMilliseconds = Math.Max(0, maxMediaDelayMilliseconds);
        _maxMediaBytes = Math.Max(0, maxMediaBytes);
        _nowMilliseconds = nowMilliseconds ?? (() => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency));

        _connect = connect;

        if (startWriter)
        {
            _writer = new Thread(WriteLoop)
            {
                IsBackground = true,
                Name = "turn-tcp-send"
            };
            _writer.Start();
        }
    }

    /// <summary>
    /// The RTP packets dropped because the connection couldn't take them in time.
    /// </summary>
    public long MediaPacketsDropped => Interlocked.Read(ref _mediaPacketsDropped);

    /// <summary>
    /// The bytes of RTP dropped, as framed for the TURN server.
    /// </summary>
    public long MediaBytesDropped => Interlocked.Read(ref _mediaBytesDropped);

    /// <summary>
    /// The bytes of RTP waiting to be sent.
    /// </summary>
    internal int QueuedMediaBytes
    {
        get { lock (_lock) { return _queuedMediaBytes; } }
    }

    /// <summary>
    /// The bytes waiting to be sent, RTP or not.
    /// </summary>
    internal int QueuedBytes
    {
        get { lock (_lock) { return _queuedBytes; } }
    }

    /// <summary>
    /// Whether the queue has been disposed of, or its connection has gone.
    /// </summary>
    internal bool IsDisposed
    {
        get { lock (_lock) { return _disposed; } }
    }

    /// <summary>
    /// Queues a frame for the TURN server.
    /// </summary>
    /// <param name="frame">The frame, as the server is to get it.</param>
    /// <param name="isMedia">True for RTP, which is dropped if it can't be sent in time.</param>
    /// <returns>False if the frame won't be sent: the queue has gone, or it's RTP and more RTP than
    /// the queue holds.</returns>
    public bool Enqueue(byte[] frame, bool isMedia)
        => Enqueue(frame.AsMemory(), null, isMedia);

    /// <summary>
    /// Queues a frame and takes ownership of its buffer owner.
    /// </summary>
    public bool Enqueue(ReadOnlyMemory<byte> frame, IDisposable memoryOwner, bool isMedia)
    {
        try
        {
            if (frame.IsEmpty)
            {
                return false;
            }

            lock (_lock)
            {
                if (_disposed)
                {
                    return false;
                }

                var now = _nowMilliseconds();
                DropStaleMedia(now);

                if (isMedia)
                {
                    if (frame.Length > _maxMediaBytes)
                    {
                        // It would never fit, so there's no making room for it.
                        CountDrop(frame.Length, now);
                        return false;
                    }

                    // Make room by dropping the oldest RTP, the least use to the far end.
                    var node = _queue.First;
                    while (node is not null && _queuedMediaBytes + frame.Length > _maxMediaBytes)
                    {
                        var next = node.Next;
                        if (node.Value.IsMedia)
                        {
                            Drop(node, now);
                        }
                        node = next;
                    }

                    _queuedMediaBytes += frame.Length;
                }

                _queue.AddLast(new Entry(frame, memoryOwner, isMedia, now));
                memoryOwner = null;
                _queuedBytes += frame.Length;
                Monitor.Pulse(_lock);
                return true;
            }
        }
        finally
        {
            memoryOwner?.Dispose();
        }
    }

    /// <summary>
    /// Writes the next frame, if there is one and the connection can take it. The writer thread does
    /// this; tests that don't start it call it themselves.
    /// </summary>
    /// <param name="waitMilliseconds">How long to wait for the connection to take more.</param>
    /// <returns>True if a frame was written.</returns>
    internal bool WriteNext(int waitMilliseconds)
    {
        lock (_lock)
        {
            DropStaleMedia(_nowMilliseconds());
            if (_queue.Count == 0)
            {
                return false;
            }
        }

        if (!_target.WaitWritable(waitMilliseconds))
        {
            return false;
        }

        Entry entry;
        lock (_lock)
        {
            // RTP may have gone stale while waiting.
            DropStaleMedia(_nowMilliseconds());

            if (_queue.Count == 0)
            {
                return false;
            }

            entry = _queue.First.Value;
            _queue.RemoveFirst();
            _queuedBytes -= entry.Frame.Length;
            if (entry.IsMedia)
            {
                _queuedMediaBytes -= entry.Frame.Length;
            }
        }

        try
        {
            _target.Write(entry.Frame);

            if (_writeFailures > 0)
            {
                logger.LogDebug("TURN TCP send to {Name} working again after {WriteFailures} failed writes.", _name, _writeFailures);
                _writeFailures = 0;
            }
        }
        catch (SocketException sockExcp)
        {
            // The frame is lost, as a datagram would be. The connection may be failing, which the
            // receive side and the ICE checks notice: each failure needn't be logged.
            if (_writeFailures++ == 0)
            {
                logger.LogWarning("TURN TCP send to {Name} failed ({SocketErrorCode}). {ErrorMessage}", _name, sockExcp.SocketErrorCode, sockExcp.Message);
            }
        }
        catch (Exception excp) when (!(excp is ObjectDisposedException))
        {
            // A TLS stream reports its socket's failures as IOExceptions, and one not yet authenticated
            // as an InvalidOperationException. Neither is a reason to stop sending what comes next.
            if (_writeFailures++ == 0)
            {
                logger.LogWarning("TURN TCP send to {Name} failed. {ErrorMessage}", _name, excp.Message);
            }
        }
        finally
        {
            entry.Owner?.Dispose();
        }

        return true;
    }

    /// <summary>
    /// Stops the writer and drops anything still queued.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var entry in _queue)
            {
                entry.Owner?.Dispose();
            }
            _queue.Clear();
            _queuedBytes = 0;
            _queuedMediaBytes = 0;
            Monitor.PulseAll(_lock);
        }
    }

    private void WriteLoop()
    {
        try
        {
            if (_connect != null && !_connect())
            {
                Dispose();
                return;
            }

            while (true)
            {
                lock (_lock)
                {
                    while (!_disposed && _queue.Count == 0)
                    {
                        Monitor.Wait(_lock, DROP_LOG_INTERVAL_MILLISECONDS);
                        LogDropsIfDue(_nowMilliseconds());
                    }

                    if (_disposed)
                    {
                        return;
                    }
                }

                WriteNext(WRITABLE_WAIT_MILLISECONDS);

                lock (_lock)
                {
                    LogDropsIfDue(_nowMilliseconds());
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // The connection has been closed, so nothing else can be sent on it.
            Dispose();
        }
        catch (Exception excp)
        {
            logger.LogError(excp, "TURN TCP send to {Name} stopped. {ErrorMessage}", _name, excp.Message);
            Dispose();
        }
    }

    /// <summary>
    /// Drops the RTP that has waited too long. Must be called with the lock held.
    /// </summary>
    private void DropStaleMedia(long now)
    {
        if (_queuedMediaBytes == 0)
        {
            return;
        }

        var node = _queue.First;
        while (node != null)
        {
            var next = node.Next;
            if (node.Value.IsMedia)
            {
                if (now - node.Value.QueuedAt <= _maxMediaDelayMilliseconds)
                {
                    // RTP is queued in order, so the rest is newer still.
                    break;
                }

                Drop(node, now);
            }
            node = next;
        }
    }

    /// <summary>
    /// Takes an RTP frame out of the queue and counts it dropped. Must be called with the lock held.
    /// </summary>
    private void Drop(LinkedListNode<Entry> node, long now)
    {
        int length = node.Value.Frame.Length;
        _queue.Remove(node);
        node.Value.Owner?.Dispose();
        _queuedBytes -= length;
        _queuedMediaBytes -= length;
        CountDrop(length, now);
    }

    /// <summary>
    /// Counts a dropped RTP frame and logs the first of a run. Must be called with the lock held.
    /// </summary>
    private void CountDrop(int length, long now)
    {
        Interlocked.Increment(ref _mediaPacketsDropped);
        Interlocked.Add(ref _mediaBytesDropped, length);
        _unloggedDrops++;
        _unloggedDropBytes += length;

        if (!_dropping)
        {
            _dropping = true;
            _dropsLoggedAt = now;
            logger.LogWarning("TURN TCP connection to {Name} can't keep up: dropping RTP that has waited over {MaxDelay} ms.", _name, _maxMediaDelayMilliseconds);
        }
        else
        {
            LogDropsIfDue(now);
        }
    }

    /// <summary>
    /// Logs the drops since they were last logged, if it's time to. Must be called with the lock held.
    /// </summary>
    private void LogDropsIfDue(long now)
    {
        if (!_dropping || now - _dropsLoggedAt < DROP_LOG_INTERVAL_MILLISECONDS)
        {
            return;
        }

        if (_unloggedDrops > 0)
        {
            logger.LogWarning("TURN TCP connection to {Name} dropped {Packets} RTP packets ({Bytes} bytes) in {Seconds:0.#} s, {Total} in all.",
                _name, _unloggedDrops, _unloggedDropBytes, (now - _dropsLoggedAt) / 1000.0, MediaPacketsDropped);
            _dropsLoggedAt = now;
            _unloggedDrops = 0;
            _unloggedDropBytes = 0;
        }
        else
        {
            logger.LogInformation("TURN TCP connection to {Name} has caught up, {Total} RTP packets dropped in all.", _name, MediaPacketsDropped);
            _dropping = false;
        }
    }
}

/// <summary>
/// A TURN client's TCP connection to its server, written to directly.
/// </summary>
internal sealed class TurnTcpSocketTarget : TurnTcpSendQueue.ITarget
{
    private readonly Socket _socket;

    public TurnTcpSocketTarget(Socket socket)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
    }

    /// <inheritdoc/>
    public bool WaitWritable(int timeoutMilliseconds) => WaitWritable(_socket, timeoutMilliseconds);

    /// <inheritdoc/>
    public void Write(ReadOnlyMemory<byte> frame)
    {
#if NETSTANDARD2_1_OR_GREATER || NETCOREAPP3_1_OR_GREATER
        _socket.Send(frame.Span, SocketFlags.None);
#else
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(frame, out var segment))
        {
            _socket.Send(segment.Array, segment.Offset, segment.Count, SocketFlags.None);
        }
        else
        {
            var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(frame.Length);
            try
            {
                frame.Span.CopyTo(rented);
                _socket.Send(rented, 0, frame.Length, SocketFlags.None);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
#endif
    }

    /// <summary>
    /// Waits for a socket to be able to take more data. Polling for it, unlike a send, honours
    /// TCP_NOTSENT_LOWAT on Apple's platforms as well as on Linux, where a send that fits the send buffer
    /// goes straight in.
    /// </summary>
    /// <returns>True if the socket can take more, or has failed: a send on a failed socket fails
    /// at once, which is how the failure is noticed and reported.</returns>
    internal static bool WaitWritable(Socket socket, int timeoutMilliseconds)
    {
        try
        {
            return socket.Poll(timeoutMilliseconds * 1000, SelectMode.SelectWrite) ||
                socket.Poll(0, SelectMode.SelectError);
        }
        catch (SocketException)
        {
            return true;
        }
    }
}
