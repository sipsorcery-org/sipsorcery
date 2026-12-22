//-----------------------------------------------------------------------------
// Filename: RTPSessionSecureContextBufferingUnitTest.cs
//
// Description: Unit tests for the buffering of RTP and RTCP packets that arrive
// before the SRTP context is ready. A remote peer starts sending as soon as its
// own DTLS handshake completes which can precede this end finishing its SRTP set
// up. Those packets used to be logged and thrown away which, for a receiver,
// very often lost part or all of the opening key frame.
//
// History:
// 18 Sep 2026  Aaron Clauson   Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionSecureContextBufferingUnitTest
    {
        private const int DUMMY_LOCAL_PORT = 10000;

        private readonly ILogger logger;

        public RTPSessionSecureContextBufferingUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Test harness that exposes the receive entry point and the secure context set up,
        /// both of which are called by the transport and DTLS layers in a live session.
        /// </summary>
        private class TestRTPSession : RTPSession
        {
            public TestRTPSession(RtpSessionConfig config) : base(config)
            { }

            public void Receive(byte[] buffer)
            {
                OnReceive(DUMMY_LOCAL_PORT, new IPEndPoint(IPAddress.Loopback, 12000), buffer);
            }

            /// <summary>
            /// Stands in for the DTLS handshake completing. The protect/unprotect delegates
            /// are pass throughs so the test packets are left untouched.
            /// </summary>
            public void CompleteSecureContext()
            {
                SetGlobalSecurityContext(PassThrough, PassThrough, PassThrough, PassThrough);
            }

            private static int PassThrough(byte[] payload, int length, out int outputBufferLength)
            {
                outputBufferLength = length;
                return 0;
            }
        }

        private static TestRTPSession CreateSecureSession()
        {
            var session = new TestRTPSession(new RtpSessionConfig
            {
                RtpSecureMediaOption = RtpSecureMediaOptionEnum.DtlsSrtp
            });

            session.addTrack(new MediaStreamTrack(
                SDPMediaTypesEnum.audio,
                false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));

            return session;
        }

        /// <summary>
        /// Builds a minimal PCMU RTP packet. The payload ID is what the session uses to
        /// match the packet to the audio stream. With a TWCC extension ID it also has the
        /// sequence number as its transport-wide one.
        /// </summary>
        private static byte[] CreateRtpPacket(ushort seqNum, int twccID = 0)
        {
            var packet = new RTPPacket(80);
            packet.Header.PayloadType = (int)SDPWellKnownMediaFormatsEnum.PCMU;
            packet.Header.SequenceNumber = seqNum;
            packet.Header.SyncSource = 1234;
            packet.Header.Timestamp = (uint)(seqNum * 160);
            if (twccID != 0)
            {
                packet.Header.HeaderExtensionFlag = 1;
                packet.Header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE;
                packet.Header.ExtensionLength = 1;
                packet.Header.ExtensionPayload = new byte[] { (byte)((twccID << 4) | 1), (byte)(seqNum >> 8), (byte)seqNum, 0 };
            }
            return packet.GetBytes();
        }

        /// <summary>
        /// The core of the fix. Packets that arrive while the secure context is still being
        /// set up must be held and then delivered, in arrival order, once it is ready.
        /// </summary>
        [Fact]
        public void PacketsBeforeSecureContextReady_AreDeliveredOnceContextReady()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) => received.Add(pkt.Header.SequenceNumber);

                session.Receive(CreateRtpPacket(1));
                session.Receive(CreateRtpPacket(2));
                session.Receive(CreateRtpPacket(3));

                Assert.Empty(received);

                session.CompleteSecureContext();

                Assert.Equal(new ushort[] { 1, 2, 3 }, received);
            }
        }

        /// <summary>
        /// A held packet keeps the time it was received: in its header, and in the transport-wide congestion control
        /// feedback. A browser probes for bandwidth with its first packets, and works out what the path carries from
        /// how far apart the feedback says they arrived. Timed when they were delivered instead, they all seemed to
        /// arrive at once, so it threw the probe away and its bitrate took far longer to climb.
        /// </summary>
        [Fact]
        public void HeldPackets_KeepTheTimeTheyWereReceived()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const int twccID = 5;
            // Less than the sleeps between the packets, for the clocks' resolution.
            const int minimumGapMilliseconds = 40;

            using (var session = CreateSecureSession())
            {
                var stream = session.AudioStreamList[0];
                stream.RemoteTrack = new MediaStreamTrack(
                    SDPMediaTypesEnum.audio,
                    true,
                    new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) },
                    MediaStreamStatusEnum.SendRecv,
                    null,
                    new Dictionary<int, RTPHeaderExtension> { { twccID, new TransportWideCCExtension(twccID) } });
                stream.UpdateTransportWideCCHeaderExtension();

                var receivedTimes = new List<DateTime>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) => receivedTimes.Add(pkt.Header.ReceivedTime);

                for (ushort i = 1; i <= 3; i++)
                {
                    session.Receive(CreateRtpPacket(i, twccID));
                    Thread.Sleep(minimumGapMilliseconds + 10);
                }

                session.CompleteSecureContext();

                var feedback = Assert.Single(stream.TransportWideCC.Feedback.Build(1));
                Assert.Equal(3, feedback.PacketStatuses.Count);
                Assert.All(feedback.PacketStatuses.Skip(1), x => Assert.True(x.Delta >= minimumGapMilliseconds * 1000,
                    $"Packet {x.SequenceNumber} was reported {x.Delta} microseconds after the one before."));

                Assert.Equal(3, receivedTimes.Count);
                Assert.All(receivedTimes.Skip(1).Zip(receivedTimes, (next, previous) => next - previous),
                    gap => Assert.True(gap.TotalMilliseconds >= minimumGapMilliseconds, $"A packet's received time was {gap} after the one before."));
            }
        }

        /// <summary>
        /// Once the context is ready packets must flow straight through, and the drain must
        /// not replay anything a second time.
        /// </summary>
        [Fact]
        public void PacketsAfterSecureContextReady_AreDeliveredOnce()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) => received.Add(pkt.Header.SequenceNumber);

                session.Receive(CreateRtpPacket(1));
                session.CompleteSecureContext();
                session.Receive(CreateRtpPacket(2));
                session.Receive(CreateRtpPacket(3));

                Assert.Equal(new ushort[] { 1, 2, 3 }, received);
            }
        }

        /// <summary>
        /// A packet received while the held ones are being delivered (from an event handler here, as a
        /// receive thread would) comes after them, not in among them.
        /// </summary>
        [Fact]
        public void PacketsReceivedWhileHeldOnesAreDelivered_ComeAfterThem()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) =>
                {
                    received.Add(pkt.Header.SequenceNumber);
                    if (pkt.Header.SequenceNumber == 1)
                    {
                        session.Receive(CreateRtpPacket(4));
                    }
                };

                session.Receive(CreateRtpPacket(1));
                session.Receive(CreateRtpPacket(2));
                session.Receive(CreateRtpPacket(3));
                session.CompleteSecureContext();
                session.Receive(CreateRtpPacket(5));

                Assert.Equal(new ushort[] { 1, 2, 3, 4, 5 }, received);
            }
        }

        /// <summary>
        /// The held packets are delivered on one thread (here the one that readied the context, as
        /// setting a description does) while a socket's receive thread carries on. What that thread
        /// receives meanwhile is queued behind them and delivered by the same thread, in order: a
        /// stream's depacketiser is never used by two threads at once. Before, it was delivered on
        /// the receive thread straight away, and an H.264 depacketiser used by both threads threw.
        /// </summary>
        [Fact]
        public void PacketsReceivedOnAnotherThreadMeanwhile_AreDeliveredInOrderOnOneThread()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<(ushort Seq, int Thread)>();
                int inHandler = 0;
                bool overlapped = false;
                session.OnRtpPacketReceived += (ep, mediaType, pkt) =>
                {
                    if (System.Threading.Interlocked.Increment(ref inHandler) > 1)
                    {
                        overlapped = true;
                    }
                    lock (received)
                    {
                        received.Add((pkt.Header.SequenceNumber, System.Environment.CurrentManagedThreadId));
                    }
                    if (pkt.Header.SequenceNumber == 1)
                    {
                        // The receive thread gets 4 while 1 is still being handled.
                        var receiveThread = new System.Threading.Thread(() => session.Receive(CreateRtpPacket(4)));
                        receiveThread.Start();
                        Assert.True(receiveThread.Join(System.TimeSpan.FromSeconds(5)), "the receive thread was held up");
                    }
                    System.Threading.Interlocked.Decrement(ref inHandler);
                };

                session.Receive(CreateRtpPacket(1));
                session.Receive(CreateRtpPacket(2));
                session.Receive(CreateRtpPacket(3));
                session.CompleteSecureContext();

                Assert.False(overlapped);
                Assert.Equal(new ushort[] { 1, 2, 3, 4 }, received.ConvertAll(r => r.Seq));
                Assert.All(received, r => Assert.Equal(System.Environment.CurrentManagedThreadId, r.Thread));
            }
        }

        /// <summary>
        /// A held packet that fails (here an application handler throws, as a corrupted depacketiser
        /// did) is logged as on the receive path. The rest are still delivered, and readying the
        /// context, which setting a remote description does, doesn't fail.
        /// </summary>
        [Fact]
        public void AHeldPacketThatFails_DoesntStopTheOthersOrFailTheSetUp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) =>
                {
                    received.Add(pkt.Header.SequenceNumber);
                    if (pkt.Header.SequenceNumber == 2)
                    {
                        throw new System.ArgumentOutOfRangeException("index");
                    }
                };

                session.Receive(CreateRtpPacket(1));
                session.Receive(CreateRtpPacket(2));
                session.Receive(CreateRtpPacket(3));
                session.CompleteSecureContext();
                session.Receive(CreateRtpPacket(4));

                Assert.Equal(new ushort[] { 1, 2, 3, 4 }, received);
            }
        }

        /// <summary>
        /// A peer that never completes its handshake must not be able to grow the queue. The
        /// bound is on packet count and the oldest are the ones discarded.
        /// </summary>
        [Fact]
        public void PendingPackets_AreBoundedByCount()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) => received.Add(pkt.Header.SequenceNumber);

                int sendCount = RTPSession.PENDING_SECURE_PACKETS_MAX_COUNT + 10;

                for (ushort seqNum = 1; seqNum <= sendCount; seqNum++)
                {
                    session.Receive(CreateRtpPacket(seqNum));
                }

                session.CompleteSecureContext();

                Assert.Equal(RTPSession.PENDING_SECURE_PACKETS_MAX_COUNT, received.Count);
                Assert.Equal((ushort)(sendCount - RTPSession.PENDING_SECURE_PACKETS_MAX_COUNT + 1), received[0]);
                Assert.Equal((ushort)sendCount, received[received.Count - 1]);
            }
        }

        /// <summary>
        /// A session with no security has no window to buffer for. Packets must be delivered
        /// as they arrive.
        /// </summary>
        [Fact]
        public void NonSecureSession_DeliversPacketsImmediately()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var session = new TestRTPSession(new RtpSessionConfig
            {
                RtpSecureMediaOption = RtpSecureMediaOptionEnum.None
            });

            session.addTrack(new MediaStreamTrack(
                SDPMediaTypesEnum.audio,
                false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));

            using (session)
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) => received.Add(pkt.Header.SequenceNumber);

                session.Receive(CreateRtpPacket(1));

                Assert.Single(received);
            }
        }

        /// <summary>
        /// Closing the session must not replay buffered packets to an application that has
        /// already torn down.
        /// </summary>
        [Fact]
        public void PendingPackets_AreDiscardedOnClose()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = CreateSecureSession())
            {
                var received = new List<ushort>();
                session.OnRtpPacketReceived += (ep, mediaType, pkt) => received.Add(pkt.Header.SequenceNumber);

                session.Receive(CreateRtpPacket(1));
                session.Close("normal");
                session.CompleteSecureContext();

                Assert.Empty(received);
            }
        }
    }
}
