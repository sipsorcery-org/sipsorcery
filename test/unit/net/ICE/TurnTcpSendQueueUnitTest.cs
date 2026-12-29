//-----------------------------------------------------------------------------
// Filename: TurnTcpSendQueueUnitTest.cs
//
// Description: Unit tests for the send side of a TURN client's TCP connection:
// a stalled connection must not let RTP build up past the queue's bound, must
// never drop STUN, TURN, DTLS or RTCP, and must keep the order of what it sends.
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
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TurnTcpSendQueueUnitTest
    {
        private const int MEDIA_FRAME_LENGTH = 200;
        private const int FRAME_INTERVAL_MILLISECONDS = 20;
        private const int MAX_DELAY_MILLISECONDS = 100;

        /// <summary>
        /// The most a stalled TURN TCP socket's system should hold unsent: a little over the 8 KB send
        /// buffer used where there's no TCP_NOTSENT_LOWAT, well under a default send buffer.
        /// </summary>
        private const int MAX_HELD_BY_SENDER = 32 * 1024;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public TurnTcpSendQueueUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A connection that takes data only when told to.
        /// </summary>
        private sealed class FakeTarget : TurnTcpSendQueue.ITarget
        {
            public volatile bool Writable;
            public readonly List<byte[]> Written = new List<byte[]>();

            public bool WaitWritable(int timeoutMilliseconds) => Writable;

            public void Write(ReadOnlyMemory<byte> frame)
            {
                lock (Written)
                {
                    Written.Add(frame.ToArray());
                }
            }
        }

        /// <summary>
        /// An RTP frame numbered so the order it's written in can be checked: the number goes in the
        /// sequence number's place.
        /// </summary>
        private static byte[] Media(int number, int length = MEDIA_FRAME_LENGTH)
        {
            var frame = new byte[length];
            frame[0] = 0x80;
            frame[1] = 0x6F;
            frame[2] = (byte)(number >> 8);
            frame[3] = (byte)number;
            return frame;
        }

        /// <summary>
        /// A STUN-like frame, which is never dropped, numbered the same way.
        /// </summary>
        private static byte[] Control(int number)
        {
            var frame = new byte[20];
            frame[0] = 0x00;
            frame[1] = 0x01;
            frame[2] = (byte)(number >> 8);
            frame[3] = (byte)number;
            return frame;
        }

        private static int NumberOf(byte[] frame) => (frame[2] << 8) | frame[3];

        private static bool IsMedia(byte[] frame) => frame[0] == 0x80;

        /// <summary>
        /// The bound the queue keeps RTP to: what arrives in <see cref="MAX_DELAY_MILLISECONDS"/>, the
        /// newest frame included.
        /// </summary>
        private const int MEDIA_BOUND_BYTES = (MAX_DELAY_MILLISECONDS / FRAME_INTERVAL_MILLISECONDS + 1) * MEDIA_FRAME_LENGTH;

        /// <summary>
        /// A connection that has stalled for five seconds of a 50 packet a second stream holds no more
        /// than the queue's delay worth of RTP, counts the rest dropped, and never blocks the sender.
        /// </summary>
        [Fact]
        public void StalledConnection_MediaBacklogStaysWithinDelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            long now = 0;
            var target = new FakeTarget();
            using var queue = new TurnTcpSendQueue("stalled", target, MAX_DELAY_MILLISECONDS, 1024 * 1024, false, () => now);

            const int FRAMES = 250;
            for (int i = 0; i < FRAMES; i++)
            {
                now = i * FRAME_INTERVAL_MILLISECONDS;
                Assert.True(queue.Enqueue(Media(i), true));
                Assert.False(queue.WriteNext(0));
                Assert.True(queue.QueuedMediaBytes <= MEDIA_BOUND_BYTES, $"{queue.QueuedMediaBytes} bytes of RTP queued at {now} ms, more than the {MEDIA_BOUND_BYTES} the delay allows.");
            }

            int queued = queue.QueuedMediaBytes / MEDIA_FRAME_LENGTH;
            Assert.Equal(FRAMES - queued, queue.MediaPacketsDropped);
            Assert.Equal((FRAMES - queued) * MEDIA_FRAME_LENGTH, queue.MediaBytesDropped);
            Assert.Empty(target.Written);

            // Once the connection takes data again only the recent RTP goes, in order.
            target.Writable = true;
            while (queue.WriteNext(0)) { }

            Assert.Equal(queued, target.Written.Count);
            Assert.All(target.Written, x => Assert.True(now - NumberOf(x) * FRAME_INTERVAL_MILLISECONDS <= MAX_DELAY_MILLISECONDS));
            Assert.Equal(target.Written.Select(NumberOf).OrderBy(x => x), target.Written.Select(NumberOf));
            Assert.Equal(0, queue.QueuedBytes);
        }

        /// <summary>
        /// STUN, TURN requests, DTLS and RTCP wait however long the connection is stalled, and go in the
        /// order they were queued in, among the RTP that's still recent enough to send.
        /// </summary>
        [Fact]
        public void StalledConnection_NeverDropsControlAndKeepsOrder()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            long now = 0;
            var target = new FakeTarget();
            using var queue = new TurnTcpSendQueue("stalled", target, MAX_DELAY_MILLISECONDS, 1024 * 1024, false, () => now);

            const int FRAMES = 250;
            var controlNumbers = new List<int>();
            for (int i = 0; i < FRAMES; i++)
            {
                now = i * FRAME_INTERVAL_MILLISECONDS;
                if (i % 10 == 0)
                {
                    Assert.True(queue.Enqueue(Control(i), false));
                    controlNumbers.Add(i);
                }
                else
                {
                    Assert.True(queue.Enqueue(Media(i), true));
                }
                queue.WriteNext(0);
                Assert.True(queue.QueuedMediaBytes <= MEDIA_BOUND_BYTES);
            }

            target.Writable = true;
            while (queue.WriteNext(0)) { }

            Assert.Equal(controlNumbers, target.Written.Where(x => !IsMedia(x)).Select(NumberOf));
            Assert.Equal(target.Written.Select(NumberOf).OrderBy(x => x), target.Written.Select(NumberOf));
            Assert.All(target.Written.Where(IsMedia), x => Assert.True(now - NumberOf(x) * FRAME_INTERVAL_MILLISECONDS <= MAX_DELAY_MILLISECONDS));
            Assert.Equal(FRAMES - target.Written.Count, queue.MediaPacketsDropped);
        }

        /// <summary>
        /// RTP that ages while waiting for the connection is dropped before it's written, not just when
        /// more is queued.
        /// </summary>
        [Fact]
        public void MediaGoingStaleWhileWaiting_IsDroppedNotWritten()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            long now = 0;
            var target = new FakeTarget();
            using var queue = new TurnTcpSendQueue("stalled", target, MAX_DELAY_MILLISECONDS, 1024 * 1024, false, () => now);

            queue.Enqueue(Media(1), true);
            queue.Enqueue(Control(2), false);
            queue.Enqueue(Media(3), true);

            now = MAX_DELAY_MILLISECONDS + 1;
            target.Writable = true;
            while (queue.WriteNext(0)) { }

            Assert.Single(target.Written);
            Assert.Equal(2, NumberOf(target.Written[0]));
            Assert.Equal(2, queue.MediaPacketsDropped);
        }

        /// <summary>
        /// However recent, RTP over the queue's byte limit makes room by dropping the oldest RTP.
        /// </summary>
        [Fact]
        public void MediaOverByteLimit_DropsOldestMedia()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            long now = 0;
            var target = new FakeTarget();
            const int LIMIT_FRAMES = 4;
            using var queue = new TurnTcpSendQueue("burst", target, 60_000, LIMIT_FRAMES * MEDIA_FRAME_LENGTH, false, () => now);

            queue.Enqueue(Control(0), false);
            for (int i = 1; i <= 10; i++)
            {
                Assert.True(queue.Enqueue(Media(i), true));
                Assert.True(queue.QueuedMediaBytes <= LIMIT_FRAMES * MEDIA_FRAME_LENGTH);
            }

            // A frame bigger than the whole limit can't be queued at all.
            Assert.False(queue.Enqueue(Media(11, LIMIT_FRAMES * MEDIA_FRAME_LENGTH + 1), true));

            target.Writable = true;
            while (queue.WriteNext(0)) { }

            Assert.Equal(new[] { 0, 7, 8, 9, 10 }, target.Written.Select(NumberOf));
            Assert.Equal(7, queue.MediaPacketsDropped);
        }

        /// <summary>
        /// Once disposed of, a queue takes nothing more.
        /// </summary>
        [Fact]
        public void DisposedQueue_RefusesFrames()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var target = new FakeTarget { Writable = true };
            var queue = new TurnTcpSendQueue("disposed", target, MAX_DELAY_MILLISECONDS, 1024 * 1024, false);
            queue.Enqueue(Control(1), false);
            queue.Dispose();

            Assert.True(queue.IsDisposed);
            Assert.False(queue.Enqueue(Control(2), false));
            Assert.False(queue.WriteNext(0));
            Assert.Empty(target.Written);
        }

        /// <summary>
        /// Which relayed packets can be dropped: RTP, and not RTCP, DTLS or STUN.
        /// </summary>
        [Fact]
        public void IsRtp_TellsRtpFromWhatMustNotBeDropped()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var rtpPacket = new RTPPacket(160);
            rtpPacket.Header.PayloadType = 9;
            rtpPacket.Header.SequenceNumber = 1;
            var rtp = rtpPacket.GetBytes();
            var rtpWithMarker = (byte[])rtp.Clone();
            rtpWithMarker[1] |= 0x80;
            var receiverReport = new RTCPReceiverReport(1, null).GetBytes();
            var dtls = new byte[] { 22, 0xFE, 0xFD, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            var stun = new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);

            Assert.True(RtpIceChannel.IsRtp(rtp));
            Assert.True(RtpIceChannel.IsRtp(rtpWithMarker));
            Assert.False(RtpIceChannel.IsRtp(receiverReport));
            Assert.False(RtpIceChannel.IsRtp(dtls));
            Assert.False(RtpIceChannel.IsRtp(stun));
            Assert.False(RtpIceChannel.IsRtp(new byte[] { 0x80 }));
            Assert.False(RtpIceChannel.IsRtp(null));
        }

        /// <summary>
        /// A TURN TCP socket has Nagle's algorithm off and, where the system can't limit only the unsent
        /// data, a small send buffer instead of the megabyte an RTP socket gets.
        /// </summary>
        [Fact]
        public void ConfiguredSocket_HasNoNagleAndASmallSendBuffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.SendBufferSize = 1000000;

            IceServerConnections.ConfigureTurnTcpSocket(socket, new STUNUri(STUNSchemesEnum.turn, "127.0.0.1", 3478));

            Assert.True(socket.NoDelay);

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Assert.Equal(RtpIceChannel.TURN_TCP_SEND_BUFFER_SIZE, socket.SendBufferSize);
            }
        }

        /// <summary>
        /// Over a real connection whose far end stops reading: the sender is never blocked, the RTP waiting
        /// stays within what the queue's delay allows, what goes into the socket stops once its buffers
        /// are full rather than growing with what's sent, and a STUN message queued during the stall
        /// arrives, whole and in order, once the far end reads again.
        /// </summary>
        [Fact]
        public async Task StalledSocket_BacklogStaysBoundedAndControlGetsThrough()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const int FRAME_LENGTH = 1000;
            const int STALL_MILLISECONDS = 1500;

            // The most time the far end's buffers get to fill. They aren't the sender's to limit: SO_RCVBUF
            // on the listener isn't kept by every system's accepted sockets, and macOS grows the receive
            // buffer of a socket that isn't read, to hundreds of kilobytes on some runs and past the
            // megabyte and a half sent in a fixed stall on others.
            const int FILL_TIMEOUT_MILLISECONDS = 20000;

            // A STUN message, framed by its own header, which must never be dropped.
            var stunMessage = new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);
            Func<byte[], bool> isStun = frame => frame[0] == 0x00 && frame[1] == 0x01;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Server.ReceiveBufferSize = 4096;
            listener.Start();

            var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            IceServerConnections.ConfigureTurnTcpSocket(client, new STUNUri(STUNSchemesEnum.turn, "127.0.0.1", 3478));
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            var server = listener.AcceptSocket();

            var target = new CountingTarget(new TurnTcpSocketTarget(client));
            var queue = new TurnTcpSendQueue("stalled socket", target, MAX_DELAY_MILLISECONDS, 1024 * 1024);

            try
            {
                // The far end reads nothing. A frame every millisecond or so until the connection's
                // buffers are full, which the first RTP dropped shows, and then for the length of the stall.
                var stall = Stopwatch.StartNew();
                long stalledAt = -1;
                long enqueued = 0;
                long slowestEnqueue = 0;
                int number = 0;
                int maxQueuedMedia = 0;
                bool controlQueued = false;

                while (true)
                {
                    if (stalledAt < 0 && queue.MediaPacketsDropped > 0)
                    {
                        stalledAt = stall.ElapsedMilliseconds;
                    }

                    bool done = stalledAt < 0
                        ? stall.ElapsedMilliseconds > FILL_TIMEOUT_MILLISECONDS
                        : stall.ElapsedMilliseconds - stalledAt >= STALL_MILLISECONDS;

                    if (done)
                    {
                        break;
                    }

                    for (int i = 0; i < 10; i++)
                    {
                        // ChannelData framing, so the far end can split the stream up again.
                        var frame = TurnChannelData.Build(0x4000, Media(number++ & 0x7FFF, FRAME_LENGTH), true);
                        long before = stall.ElapsedMilliseconds;
                        queue.Enqueue(frame, true);
                        slowestEnqueue = Math.Max(slowestEnqueue, stall.ElapsedMilliseconds - before);
                        enqueued += frame.Length;
                        maxQueuedMedia = Math.Max(maxQueuedMedia, queue.QueuedMediaBytes);
                    }

                    if (!controlQueued && stalledAt >= 0 && stall.ElapsedMilliseconds - stalledAt > STALL_MILLISECONDS / 2)
                    {
                        queue.Enqueue(stunMessage, false);
                        controlQueued = true;
                    }

                    await Task.Delay(10);
                }

                // What the far end's receive buffer took isn't the sender's to limit. What the sender's
                // system still holds is the rest.
                int heldByFarEnd = server.Available;
                long writtenDuringStall = target.BytesWritten;
                long heldBySender = writtenDuringStall - heldByFarEnd;
                double sentRate = enqueued / (double)stall.ElapsedMilliseconds;

                logger.LogDebug("Stall: buffers full after {StalledAt} ms, {Enqueued} bytes queued, {Written} written to the socket ({HeldBySender} held by the sender's system, {HeldByFarEnd} by the far end's), {Dropped} RTP packets dropped, at most {MaxQueued} bytes of RTP waiting, slowest enqueue {Slowest} ms.",
                    stalledAt, enqueued, writtenDuringStall, heldBySender, heldByFarEnd, queue.MediaPacketsDropped, maxQueuedMedia, slowestEnqueue);

                Assert.True(slowestEnqueue < 50, $"Queueing a frame took {slowestEnqueue} ms: the sender was blocked.");
                Assert.True(stalledAt >= 0,
                    $"Nothing was dropped in {stall.ElapsedMilliseconds} ms, so the socket never stalled and the test proves nothing ({writtenDuringStall} bytes written, {heldByFarEnd} waiting at the far end).");

                // The queue's delay, at the rate frames were sent, with room for scheduling.
                double delayBound = sentRate * MAX_DELAY_MILLISECONDS * 3 + FRAME_LENGTH * 10;
                Assert.True(maxQueuedMedia <= delayBound, $"Up to {maxQueuedMedia} bytes of RTP waited, more than the {delayBound:0} bytes the delay allows.");

                // The sender's system holds a little: TCP_NOTSENT_LOWAT's worth, or a small send buffer's.
                // Without either it holds a default send buffer, 128 KB or more, which can't be dropped from.
                Assert.True(heldBySender < MAX_HELD_BY_SENDER,
                    $"The sender's system held {heldBySender} bytes ({writtenDuringStall} written, {heldByFarEnd} waiting at the far end) while the far end read nothing.");

                // The far end reads again: the control frame arrives whole, and what arrives is in order.
                var received = await ReadFramesAsync(server, isStun, TimeSpan.FromSeconds(10));

                Assert.Contains(received, x => isStun(x) && x.SequenceEqual(stunMessage));
                var numbers = received.Where(IsMedia).Select(NumberOf).ToList();
                Assert.Equal(numbers.OrderBy(x => x), numbers);
            }
            finally
            {
                queue.Dispose();
                client.Close();
                server.Close();
                listener.Stop();
            }
        }

        /// <summary>
        /// Reads ChannelData and STUN frames off a connection until one matches or the time is up, and
        /// returns their contents: the RTP for ChannelData, the whole message for STUN.
        /// </summary>
        private static async Task<List<byte[]>> ReadFramesAsync(Socket socket, Func<byte[], bool> until, TimeSpan timeout)
        {
            var frames = new List<byte[]>();
            var buffer = new List<byte>();
            var chunk = new byte[65536];
            var deadline = DateTime.UtcNow + timeout;

            using var stream = new NetworkStream(socket, false);

            while (DateTime.UtcNow < deadline)
            {
                using var cts = new CancellationTokenSource(deadline - DateTime.UtcNow);
                int read;
                try
                {
                    read = await stream.ReadAsync(chunk, 0, chunk.Length, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (read == 0)
                {
                    break;
                }

                buffer.AddRange(chunk.Take(read));

                while (buffer.Count >= 4)
                {
                    int length = (buffer[2] << 8) | buffer[3];
                    bool isChannelData = TurnChannelData.IsChannelData(buffer[0]);
                    int frameLength = isChannelData ? 4 + length + TurnChannelData.GetPadding(length) : 20 + length;

                    if (buffer.Count < frameLength)
                    {
                        break;
                    }

                    var frame = isChannelData ? buffer.Skip(4).Take(length).ToArray() : buffer.Take(frameLength).ToArray();
                    buffer.RemoveRange(0, frameLength);
                    frames.Add(frame);

                    if (until(frame))
                    {
                        return frames;
                    }
                }
            }

            return frames;
        }

        /// <summary>
        /// Counts what a target takes.
        /// </summary>
        private sealed class CountingTarget : TurnTcpSendQueue.ITarget
        {
            private readonly TurnTcpSendQueue.ITarget _inner;
            private long _bytesWritten;

            public CountingTarget(TurnTcpSendQueue.ITarget inner) => _inner = inner;

            public long BytesWritten => Interlocked.Read(ref _bytesWritten);

            public bool WaitWritable(int timeoutMilliseconds) => _inner.WaitWritable(timeoutMilliseconds);

            public void Write(ReadOnlyMemory<byte> frame)
            {
                _inner.Write(frame);
                Interlocked.Add(ref _bytesWritten, frame.Length);
            }
        }
    }
}
