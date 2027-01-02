//-----------------------------------------------------------------------------
// Filename: SctpAssociationUnitTest.cs
//
// Description: Unit tests for the SctpAssociation class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// George Hazboun (georgehazboun925@gmail.com)
// 
// History:
// 31 Mar 2021	Aaron Clauson	Created, Dublin, Ireland.
// 30 Nov 2026  George Hazboun  Lossy mock transport for the PR-SCTP tests.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SctpAssociationUnitTest
    {
        private readonly ILogger logger;

        public SctpAssociationUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that two associations can exchange INIT and COOKIE packets to establish
        /// a connection.
        /// </summary>
        [Fact]
        public async Task ConnectAssociations()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            BlockingCollection<byte[]> _aOut = new BlockingCollection<byte[]>();
            BlockingCollection<byte[]> _bOut = new BlockingCollection<byte[]>();

            var aTransport = new MockB2BSctpTransport(_aOut, _bOut);
            var aAssoc = new SctpAssociation(aTransport, null, 5000, 5000, 1400, 0);
            aTransport.OnSctpPacket += aAssoc.OnPacketReceived;
            var aAssocTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            aAssoc.OnAssociationStateChanged += (state) =>
            {
                if (state == SctpAssociationState.Established)
                {
                    aAssocTcs.TrySetResult(true);
                }
            };
            _ = Task.Run(aTransport.Listen);

            var bTransport = new MockB2BSctpTransport(_bOut, _aOut);
            var bAssoc = new SctpAssociation(bTransport, null, 5000, 5000, 1400, 0);
            bTransport.OnSctpPacket += bAssoc.OnPacketReceived;
            bTransport.OnCookieEcho += bAssoc.GotCookie;
            var bAssocTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bAssoc.OnAssociationStateChanged += (state) =>
            {
                if (state == SctpAssociationState.Established)
                {
                    bAssocTcs.TrySetResult(true);
                }
            };
            _ = Task.Run(bTransport.Listen);

            aAssoc.Init();

            var combined = Task.WhenAll(aAssocTcs.Task, bAssocTcs.Task);
            var timeout = Task.Delay(TimeSpan.FromSeconds(5));
            var winner = await Task.WhenAny(combined, timeout);

            if (winner == timeout)
            {
                Assert.Fail("Associations did not establish within 5 seconds.");
            }

            Assert.Equal(SctpAssociationState.Established, aAssoc.State);
            Assert.Equal(SctpAssociationState.Established, bAssoc.State);

            aTransport.Close();
            bTransport.Close();
        }

        /// <summary>
        /// Tests that two associations can establish a connection and then send a data chunk
        /// between them.
        /// </summary>
        [Fact]
        public async Task SendDataChunk()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            (var aAssoc, var bAssoc) = AssociationTestHelper.GetConnectedAssociations(logger, 1400);
            
            string message = "hello world";
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bAssoc.OnData += (frame) => tcs.TrySetResult(Encoding.UTF8.GetString(frame.UserData));
            aAssoc.SendData(0, 0, Encoding.UTF8.GetBytes(message));

            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(3));
            var completed = await Task.WhenAny(tcs.Task, timeoutTask);

            if (completed == timeoutTask)
            {
                Assert.Fail($"Timed out after 3 seconds.");
            }

            Assert.True(tcs.Task.IsCompleted);
            Assert.Equal(message, await tcs.Task);
        }

        /// <summary>
        /// Tests sending a small fragmented data chunk between SCTP associations.
        /// </summary>
        [Fact]
        public async Task SendFragmentedDataChunk()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // Setting a very small MTU to force the sending association to use fragmented data chunks.
            ushort dummyMTU = 4;

            (var aAssoc, var bAssoc) = AssociationTestHelper.GetConnectedAssociations(logger, dummyMTU);

            string message = "hello world";
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bAssoc.OnData += (frame) => tcs.TrySetResult(Encoding.UTF8.GetString(frame.UserData));
            aAssoc.SendData(0, 0, Encoding.UTF8.GetBytes(message));

            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(3));
            var completed = await Task.WhenAny(tcs.Task, timeoutTask);

            if (completed == timeoutTask)
            {
                Assert.Fail($"Timed out after 3 seconds.");
            }

            Assert.True(tcs.Task.IsCompleted);
            Assert.Equal(message, await tcs.Task);
        }

        /// <summary>
        /// Tests sending a large fragmented data chunk between SCTP associations.
        /// </summary>
        [Fact]
        public async Task SendLargeFragmentedDataChunk()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // Setting a very small MTU to force the sending association to use fragmented data chunks.
            (var aAssoc, var bAssoc) = AssociationTestHelper.GetConnectedAssociations(logger, 1400);

            byte[] dummyData = new byte[SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW];
            Crypto.GetRandomBytes(dummyData);
            string sha256Hash = Crypto.GetSHA256Hash(dummyData);
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bAssoc.OnData += (frame) => tcs.TrySetResult(Crypto.GetSHA256Hash(frame.UserData));
            aAssoc.SendData(0, 0, dummyData);

            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(3));
            var completed = await Task.WhenAny(tcs.Task, timeoutTask);

            if (completed == timeoutTask)
            {
                Assert.Fail($"Timed out after 3 seconds.");
            }

            Assert.True(tcs.Task.IsCompleted);
            Assert.Equal(sha256Hash, await tcs.Task);
        }

        /// <summary>
        /// One end shuts down and both close: the SHUTDOWN COMPLETE carries the other end's verification tag
        /// and no T bit (RFC 4960 section 8.5.1, rule C), so the other end accepts it. It used to reflect the
        /// tag with the T bit set, which a SIPSorcery end dropped, leaving it in SHUTDOWN-ACK-SENT.
        /// </summary>
        [Fact]
        public async Task ShutdownClosesBothEnds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            aAssoc.Shutdown();

            await WaitForState(aAssoc, SctpAssociationState.Closed);
            await WaitForState(bAssoc, SctpAssociationState.Closed);

            var complete = aTransport.SentPackets.Single(x => x.Chunks.Any(c => c.KnownType == SctpChunkType.SHUTDOWN_COMPLETE));
            Assert.Equal(bAssoc.VerificationTag, complete.Header.VerificationTag);
            Assert.Equal(0, complete.Chunks.Single().ChunkFlags);
        }

        /// <summary>
        /// Both ends send a SHUTDOWN at once, as they do when both close together (RFC 4960 section 9.2):
        /// each answers the other's with a SHUTDOWN ACK, each answers that with a SHUTDOWN COMPLETE, and both
        /// close. A SHUTDOWN in SHUTDOWN-SENT used to have no rule ("no rule for SHUTDOWN in state of
        /// ShutdownSent"), and both ends stayed there.
        /// </summary>
        [Fact]
        public void SimultaneousShutdownClosesBothEnds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, aTransport, bTransport) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            // Hold every packet from here on and hand them over in the order a collision brings them, one at a
            // time on this thread, so each association sees one packet at a time as it would from its transport.
            aTransport.DropOutgoing = _ => true;
            bTransport.DropOutgoing = _ => true;
            SctpPacket Sent(MockB2BSctpTransport transport, SctpChunkType type) =>
                transport.SentPackets.Single(x => x.Chunks.Any(c => c.KnownType == type));

            aAssoc.Shutdown();
            bAssoc.Shutdown();
            Assert.Equal(SctpAssociationState.ShutdownSent, aAssoc.State);
            Assert.Equal(SctpAssociationState.ShutdownSent, bAssoc.State);

            // Each gets the other's SHUTDOWN while waiting for the ACK of its own.
            bAssoc.OnPacketReceived(Sent(aTransport, SctpChunkType.SHUTDOWN));
            aAssoc.OnPacketReceived(Sent(bTransport, SctpChunkType.SHUTDOWN));
            Assert.Equal(SctpAssociationState.ShutdownAckSent, aAssoc.State);
            Assert.Equal(SctpAssociationState.ShutdownAckSent, bAssoc.State);

            // Each gets the other's SHUTDOWN ACK.
            aAssoc.OnPacketReceived(Sent(bTransport, SctpChunkType.SHUTDOWN_ACK));
            bAssoc.OnPacketReceived(Sent(aTransport, SctpChunkType.SHUTDOWN_ACK));
            Assert.Equal(SctpAssociationState.Closed, aAssoc.State);
            Assert.Equal(SctpAssociationState.Closed, bAssoc.State);

            // And then the other's SHUTDOWN COMPLETE, once closed, which changes nothing.
            aAssoc.OnPacketReceived(Sent(bTransport, SctpChunkType.SHUTDOWN_COMPLETE));
            bAssoc.OnPacketReceived(Sent(aTransport, SctpChunkType.SHUTDOWN_COMPLETE));
            Assert.Equal(SctpAssociationState.Closed, aAssoc.State);
            Assert.Equal(SctpAssociationState.Closed, bAssoc.State);
        }

        /// <summary>
        /// An abort reaches the other end: the ABORT is sent with the other end's verification tag and the T bit
        /// clear (RFC 9260 section 8.5.1, rule B), and the other end reports it. It used to be dropped unsent.
        /// </summary>
        [Fact]
        public async Task AbortIsSentWithTheirTagAndReachesThem()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bAssoc.OnAbortReceived += (reason) => received.TrySetResult(reason);

            aAssoc.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });

            var abort = aTransport.SentPackets.Single(x => x.Chunks.Any(c => c.KnownType == SctpChunkType.ABORT));
            Assert.Equal(bAssoc.VerificationTag, abort.Header.VerificationTag);
            Assert.Equal(0, abort.Chunks.Single().ChunkFlags);

            var timeout = Task.Delay(TimeSpan.FromSeconds(5));
            Assert.Same(received.Task, await Task.WhenAny(received.Task, timeout));
            Assert.Equal("Test over.", await received.Task);
        }

        /// <summary>
        /// An abort before the other end's tag is known, while waiting for the INIT ACK, sends this end's own tag
        /// with the T bit set (RFC 9260 section 8.5.1, rule B).
        /// </summary>
        [Fact]
        public void AbortBeforeTheirTagIsKnownSendsOursWithTheTBit()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var transport = new MockB2BSctpTransport(new BlockingCollection<byte[]>(), new BlockingCollection<byte[]>())
            {
                DropOutgoing = _ => true
            };
            var assoc = new SctpAssociation(transport, null, 5000, 5000, 1400, 0);

            assoc.Init();
            Assert.Equal(SctpAssociationState.CookieWait, assoc.State);
            assoc.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });

            var abort = transport.SentPackets.Single(x => x.Chunks.Any(c => c.KnownType == SctpChunkType.ABORT));
            Assert.Equal(assoc.VerificationTag, abort.Header.VerificationTag);
            Assert.Equal(1, abort.Chunks.Single().ChunkFlags);
        }

        /// <summary>
        /// Retransmission timeouts that can't work are refused.
        /// </summary>
        [Theory]
        [InlineData(0, 1000, 60000)]
        [InlineData(1000, 0, 60000)]
        [InlineData(1000, 200, 100)]
        public void InvalidRetransmissionTimeoutsAreRefused(int initial, int minimum, int maximum)
        {
            var transport = new MockB2BSctpTransport(new BlockingCollection<byte[]>(), new BlockingCollection<byte[]>());
            var assoc = new SctpAssociation(transport, null, 5000, 5000, 1400, 0);

            Assert.Throws<ArgumentOutOfRangeException>(() => assoc.SetRetransmissionTimeouts(initial, minimum, maximum));
        }

        /// <summary>
        /// Aborting an association that was never set up, nor started, sends nothing: there's no association for the
        /// ABORT to end. The abort is still reported.
        /// </summary>
        [Fact]
        public void AbortWithNoAssociationSendsNothing()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var transport = new MockB2BSctpTransport(new BlockingCollection<byte[]>(), new BlockingCollection<byte[]>())
            {
                DropOutgoing = _ => true
            };
            var assoc = new SctpAssociation(transport, null, 5000, 5000, 1400, 0);
            string aborted = null;
            assoc.OnAborted += (cause) => aborted = cause;

            assoc.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });

            Assert.Empty(transport.SentPackets);
            Assert.Equal(nameof(SctpErrorCauseCode.UserInitiatedAbort), aborted);
        }

        /// <summary>
        /// An ABORT with the T bit set and the sender's own verification tag, the form an end sends before it knows
        /// ours, is accepted (RFC 9260 section 8.5.1, rule B). The same tag without the T bit is still dropped.
        /// </summary>
        [Fact]
        public void AbortWithTheirTagIsAcceptedOnlyWithTheTBit()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, _, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            string reason = null;
            bAssoc.OnAbortReceived += (r) => reason = r;

            SctpPacket AbortWithTheirTag(bool tBit)
            {
                var pkt = new SctpPacket(5000, 5000, aAssoc.VerificationTag);
                var chunk = new SctpAbortChunk(tBit);
                chunk.AddErrorCause(new SctpErrorUserInitiatedAbort { AbortReason = tBit ? "reflected" : "wrong" });
                pkt.AddChunk(chunk);
                return pkt;
            }

            bAssoc.OnPacketReceived(AbortWithTheirTag(false));
            Assert.Null(reason);

            bAssoc.OnPacketReceived(AbortWithTheirTag(true));
            Assert.Equal("reflected", reason);
        }

        /// <summary>
        /// An ABORT closes the association at both ends: the end that sent it, and the end that got it, which says
        /// why (RFC 9260 section 9.1). A received ABORT used to change nothing, and the association stayed
        /// established.
        /// </summary>
        [Fact]
        public async Task AbortClosesBothEnds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, _, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            string reason = null;
            bAssoc.OnAbortReceived += (r) => reason = r;

            aAssoc.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });

            Assert.Equal(SctpAssociationState.Closed, aAssoc.State);
            await WaitForState(bAssoc, SctpAssociationState.Closed);
            Assert.Equal("Test over.", reason);
        }

        /// <summary>
        /// An ABORT while waiting for the INIT ACK, the other end refusing the association, closes it as well
        /// (RFC 9260 section 9.1).
        /// </summary>
        [Fact]
        public void AbortWhileWaitingForInitAckClosesTheAssociation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var transport = new MockB2BSctpTransport(new BlockingCollection<byte[]>(), new BlockingCollection<byte[]>())
            {
                DropOutgoing = _ => true
            };
            var assoc = new SctpAssociation(transport, null, 5000, 5000, 1400, 0);
            string reason = null;
            assoc.OnAbortReceived += (r) => reason = r;

            assoc.Init();
            Assert.Equal(SctpAssociationState.CookieWait, assoc.State);

            var abortPkt = new SctpPacket(5000, 5000, assoc.VerificationTag);
            var abortChunk = new SctpAbortChunk(false);
            abortChunk.AddErrorCause(new SctpErrorUserInitiatedAbort { AbortReason = "No thanks." });
            abortPkt.AddChunk(abortChunk);
            assoc.OnPacketReceived(abortPkt);

            Assert.Equal(SctpAssociationState.Closed, assoc.State);
            Assert.Equal("No thanks.", reason);
        }

        /// <summary>
        /// An ABORT with our own verification tag and the T bit set is dropped: with the T bit set the tag must be
        /// the sender's own (RFC 9260 section 8.5.1, rule B).
        /// </summary>
        [Fact]
        public void AbortWithOurTagAndTheTBitIsDropped()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (_, bAssoc, _, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            string reason = null;
            bAssoc.OnAbortReceived += (r) => reason = r;

            var abortPkt = new SctpPacket(5000, 5000, bAssoc.VerificationTag);
            var abortChunk = new SctpAbortChunk(true);
            abortChunk.AddErrorCause(new SctpErrorUserInitiatedAbort { AbortReason = "wrong" });
            abortPkt.AddChunk(abortChunk);
            bAssoc.OnPacketReceived(abortPkt);

            Assert.Null(reason);
            Assert.Equal(SctpAssociationState.Established, bAssoc.State);
        }

        /// <summary>
        /// Chunks after an ABORT in the same packet are ignored (RFC 9260 section 3.3.7): the association has ended.
        /// </summary>
        [Fact]
        public void ChunksAfterAnAbortAreIgnored()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, _, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            int frames = 0;
            bAssoc.OnData += (_) => frames++;

            var pkt = new SctpPacket(5000, 5000, bAssoc.VerificationTag);
            var abortChunk = new SctpAbortChunk(false);
            abortChunk.AddErrorCause(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });
            pkt.AddChunk(abortChunk);
            pkt.AddChunk(new SctpDataChunk(false, true, true, aAssoc.TSN, 0, 0, 51, Encoding.UTF8.GetBytes("late")));
            bAssoc.OnPacketReceived(pkt);

            Assert.Equal(SctpAssociationState.Closed, bAssoc.State);
            Assert.Equal(0, frames);
        }

        /// <summary>
        /// A SHUTDOWN COMPLETE with the T bit set and the sender's own verification tag, the form an end
        /// without the association sends and SIPSorcery sent before, is accepted (RFC 4960 section 8.5.1,
        /// rule C) rather than dropped for having the wrong tag.
        /// </summary>
        [Fact]
        public async Task ReflectedShutdownCompleteIsAccepted()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, _, bTransport) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            // B answers A's SHUTDOWN, but A never sees the answer, so the only SHUTDOWN COMPLETE B gets is ours.
            bTransport.DropOutgoing = pkt => pkt.Chunks.Any(c => c.KnownType == SctpChunkType.SHUTDOWN_ACK);
            aAssoc.Shutdown();
            await WaitForState(bAssoc, SctpAssociationState.ShutdownAckSent);

            var reflected = new SctpPacket(5000, 5000, aAssoc.VerificationTag);
            reflected.AddChunk(new SctpChunk(SctpChunkType.SHUTDOWN_COMPLETE, 0x01));
            bAssoc.OnPacketReceived(reflected);

            Assert.Equal(SctpAssociationState.Closed, bAssoc.State);
        }

        /// <summary>
        /// The same SHUTDOWN COMPLETE with the other end's tag but no T bit is still dropped.
        /// </summary>
        [Fact]
        public async Task ShutdownCompleteWithTheirTagAndNoTBitIsDropped()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, _, bTransport) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 1400);

            bTransport.DropOutgoing = pkt => pkt.Chunks.Any(c => c.KnownType == SctpChunkType.SHUTDOWN_ACK);
            aAssoc.Shutdown();
            await WaitForState(bAssoc, SctpAssociationState.ShutdownAckSent);

            var wrongTag = new SctpPacket(5000, 5000, aAssoc.VerificationTag);
            wrongTag.AddChunk(new SctpChunk(SctpChunkType.SHUTDOWN_COMPLETE));
            bAssoc.OnPacketReceived(wrongTag);

            Assert.Equal(SctpAssociationState.ShutdownAckSent, bAssoc.State);
        }

        /// <summary>
        /// Both ends send an INIT at once and this end's is lost, as when the other end's SCTP isn't there yet,
        /// so the other end's COOKIE ECHO reaches this end while it still waits for an INIT ACK (COOKIE-WAIT).
        /// The cookie carries this end's own tag, so the association is established there and then (RFC 9260
        /// 5.2.4, action B), and data passes both ways. It used to be refused ("cannot initialise with a cookie
        /// in state CookieWait"), and the association only came up when this end sent its INIT again a second
        /// later.
        /// </summary>
        [Fact]
        public async Task CookieEchoWhileWaitingForInitAckEstablishes()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, aTransport, bTransport) = GetHeldAssociations(aAnswersWithItsOwnTag: true);

            aAssoc.Init();
            bAssoc.Init();
            Assert.Equal(SctpAssociationState.CookieWait, aAssoc.State);
            Assert.Equal(SctpAssociationState.CookieWait, bAssoc.State);

            // A's INIT never arrives. B's does, and A answers it while it waits for an answer to its own.
            aTransport.Receive(FirstSent(bTransport, SctpChunkType.INIT));
            bTransport.Receive(FirstSent(aTransport, SctpChunkType.INIT_ACK));
            Assert.Equal(SctpAssociationState.CookieEchoed, bAssoc.State);

            aTransport.Receive(FirstSent(bTransport, SctpChunkType.COOKIE_ECHO));
            Assert.Equal(SctpAssociationState.Established, aAssoc.State);

            bTransport.Receive(FirstSent(aTransport, SctpChunkType.COOKIE_ACK));
            Assert.Equal(SctpAssociationState.Established, bAssoc.State);

            // The tags and TSNs each end took from the handshake work for data both ways.
            aTransport.DropOutgoing = _ => false;
            bTransport.DropOutgoing = _ => false;
            _ = Task.Run(aTransport.Listen);
            _ = Task.Run(bTransport.Listen);

            var atA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var atB = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            aAssoc.OnData += (frame) => atA.TrySetResult(Encoding.UTF8.GetString(frame.UserData));
            bAssoc.OnData += (frame) => atB.TrySetResult(Encoding.UTF8.GetString(frame.UserData));
            aAssoc.SendData(0, 0, Encoding.UTF8.GetBytes("ping"));
            bAssoc.SendData(0, 0, Encoding.UTF8.GetBytes("pong"));

            var both = Task.WhenAll(atA.Task, atB.Task);
            var timeout = Task.Delay(TimeSpan.FromSeconds(5));
            if (await Task.WhenAny(both, timeout) == timeout)
            {
                Assert.Fail("Data did not pass both ways within 5 seconds.");
            }

            Assert.Equal("ping", await atB.Task);
            Assert.Equal("pong", await atA.Task);

            aTransport.Close();
            bTransport.Close();
        }

        /// <summary>
        /// A COOKIE ECHO that reaches an association waiting for an INIT ACK, but with a tag other than the one
        /// in its INIT, is for some other association, and is discarded (RFC 9260 5.2.4).
        /// </summary>
        [Fact]
        public void CookieEchoForAnotherTagWhileWaitingForInitAckIsDiscarded()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (aAssoc, bAssoc, aTransport, bTransport) = GetHeldAssociations(aAnswersWithItsOwnTag: false);

            aAssoc.Init();
            bAssoc.Init();
            aTransport.Receive(FirstSent(bTransport, SctpChunkType.INIT));
            bTransport.Receive(FirstSent(aTransport, SctpChunkType.INIT_ACK));
            aTransport.Receive(FirstSent(bTransport, SctpChunkType.COOKIE_ECHO));

            Assert.Equal(SctpAssociationState.CookieWait, aAssoc.State);
            Assert.DoesNotContain(aTransport.SentPackets, x => x.Chunks.Any(c => c.KnownType == SctpChunkType.COOKIE_ACK));
        }

        /// <summary>
        /// The remote party's COOKIE ECHO and this end's own INIT race each other on different threads, as they do
        /// when the DTLS handshake's thread starts the association just as the receive thread gets the remote
        /// party's. Whichever comes first, the association ends established. A COOKIE ECHO that set it up between
        /// Init finding it closed and setting COOKIE-WAIT used to be undone: it stayed in COOKIE-WAIT and dropped
        /// the data channel's first message (the browser tests' ReofferWithNoChanges on Firefox, on CI).
        /// </summary>
        [Fact]
        public async Task InitRacingTheRemotePartysCookieEchoEndsEstablished()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            for (int i = 0; i < 300; i++)
            {
                var (aAssoc, bAssoc, aTransport, bTransport) = GetHeldAssociations(aAnswersWithItsOwnTag: true);

                // B's INIT reaches A before A has started, and B echoes the cookie from A's INIT ACK.
                bAssoc.Init();
                aTransport.Receive(FirstSent(bTransport, SctpChunkType.INIT));
                bTransport.Receive(FirstSent(aTransport, SctpChunkType.INIT_ACK));
                var cookieEcho = FirstSent(bTransport, SctpChunkType.COOKIE_ECHO);

                // The INIT starts a little later each time, so between them the attempts cover the time the COOKIE
                // ECHO takes to set the association up.
                int initDelay = (i % 60) * 100;

                using (var start = new Barrier(2))
                {
                    var receive = Task.Factory.StartNew(() =>
                    {
                        start.SignalAndWait();
                        aTransport.Receive(cookieEcho);
                    }, TaskCreationOptions.LongRunning);
                    var init = Task.Factory.StartNew(() =>
                    {
                        start.SignalAndWait();
                        Thread.SpinWait(initDelay);
                        aAssoc.Init();
                    }, TaskCreationOptions.LongRunning);

                    await Task.WhenAll(receive, init);
                }

                Assert.Equal(SctpAssociationState.Established, aAssoc.State);

                aAssoc.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });
                bAssoc.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });
            }
        }

        /// <summary>
        /// Two associations on transports that hold every packet, for a test to hand over one at a time.
        /// B's transport answers an INIT with B's own tag and TSN, as <see cref="RTCSctpTransport"/> does, and
        /// A's does too if asked to, or with new random ones otherwise.
        /// </summary>
        private static (SctpAssociation a, SctpAssociation b, MockB2BSctpTransport aTransport, MockB2BSctpTransport bTransport)
            GetHeldAssociations(bool aAnswersWithItsOwnTag)
        {
            var aOut = new BlockingCollection<byte[]>();
            var bOut = new BlockingCollection<byte[]>();

            var aTransport = new MockB2BSctpTransport(aOut, bOut) { DropOutgoing = _ => true };
            var bTransport = new MockB2BSctpTransport(bOut, aOut) { DropOutgoing = _ => true };
            var aAssoc = new SctpAssociation(aTransport, null, 5000, 5000, 1400, 0);
            var bAssoc = new SctpAssociation(bTransport, null, 5000, 5000, 1400, 0);

            aTransport.SingleAssociation = aAnswersWithItsOwnTag ? aAssoc : null;
            bTransport.SingleAssociation = bAssoc;

            aTransport.OnSctpPacket += aAssoc.OnPacketReceived;
            aTransport.OnCookieEcho += aAssoc.GotCookie;
            bTransport.OnSctpPacket += bAssoc.OnPacketReceived;
            bTransport.OnCookieEcho += bAssoc.GotCookie;

            return (aAssoc, bAssoc, aTransport, bTransport);
        }

        private static SctpPacket FirstSent(MockB2BSctpTransport transport, SctpChunkType type) =>
            transport.SentPackets.First(x => x.Chunks.Any(c => c.KnownType == type));

        private static async Task WaitForState(SctpAssociation association, SctpAssociationState state)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (association.State != state && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            Assert.Equal(state, association.State);
        }
    }

    internal static class AssociationTestHelper
    {
        /// <summary>
        /// Helper method to create two SCTP associations and do the 4 way handshake to connect them.
        /// </summary>
        /// <returns>A task that will complete once the two associations are connected.</returns>
        internal static (SctpAssociation a, SctpAssociation b) GetConnectedAssociations(ILogger logger, ushort mtu)
        {
            var (a, b, _, _) = GetConnectedAssociationsWithTransports(logger, mtu);
            return (a, b);
        }

        /// <summary>
        /// As <see cref="GetConnectedAssociations"/> but also returns the transports so a test can
        /// observe or drop packets. A side set not to advertise FORWARD TSN support has the parameter
        /// stripped from the INIT or INIT ACK it sends.
        /// </summary>
        internal static (SctpAssociation a, SctpAssociation b, MockB2BSctpTransport aTransport, MockB2BSctpTransport bTransport)
            GetConnectedAssociationsWithTransports(ILogger logger, ushort mtu, bool aAdvertisesForwardTsn = true, bool bAdvertisesForwardTsn = true)
        {
            BlockingCollection<byte[]> _aOut = new BlockingCollection<byte[]>();
            BlockingCollection<byte[]> _bOut = new BlockingCollection<byte[]>();

            var aTransport = new MockB2BSctpTransport(_aOut, _bOut) { AdvertiseForwardTsn = aAdvertisesForwardTsn };
            var aAssoc = new SctpAssociation(aTransport, null, 5000, 5000, mtu, 0);
            aTransport.OnSctpPacket += aAssoc.OnPacketReceived;
            var aAssocTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            aAssoc.OnAborted += (reason) => logger.LogError("Association A aborted with {reason}.", reason);
            aAssoc.OnAssociationStateChanged += (state) =>
            {
                logger.LogDebug("Association A changed to state {state}.", state);
                if (state == SctpAssociationState.Established)
                {
                    aAssocTcs.TrySetResult(true);
                }
            };
            _ = Task.Run(aTransport.Listen);

            var bTransport = new MockB2BSctpTransport(_bOut, _aOut) { AdvertiseForwardTsn = bAdvertisesForwardTsn };
            var bAssoc = new SctpAssociation(bTransport, null, 5000, 5000, mtu, 0);
            bTransport.OnSctpPacket += bAssoc.OnPacketReceived;
            bTransport.OnCookieEcho += bAssoc.GotCookie;
            var bAssocTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bAssoc.OnAborted += (reason) => logger.LogError("Association B aborted with {reason}.", reason);
            bAssoc.OnAssociationStateChanged += (state) =>
            {
                logger.LogDebug("Association B changed to state {state}.", state);
                if (state == SctpAssociationState.Established)
                {
                    bAssocTcs.TrySetResult(true);
                }
            };
            _ = Task.Run(bTransport.Listen);

            aAssoc.Init();

            Task.WaitAll(new Task[] { aAssocTcs.Task, bAssocTcs.Task }, 5000);

            if (aAssoc.State == SctpAssociationState.Established &&
                bAssoc.State == SctpAssociationState.Established)
            {
                return (aAssoc, bAssoc, aTransport, bTransport);
            }
            else
            {
                throw new ApplicationException("GetConnectedAssociations failed to connect associations.");
            }
        }
    }

    /// <summary>
    /// This mock transport is designed so that two separate SCTP associations can
    /// exchange SCTP packets. The two SCTP associations must use the same BlockingCollections
    /// but in reverse order.
    /// </summary>
    internal class MockB2BSctpTransport : SctpTransport
    {
        private BlockingCollection<byte[]> _input;
        private BlockingCollection<byte[]> _output;

        private bool _exit;

        public event Action<SctpPacket> OnSctpPacket;
        public event Action<SctpTransportCookie> OnCookieEcho;

        /// <summary>
        /// Outgoing packets this returns true for are recorded but not delivered.
        /// </summary>
        public Func<SctpPacket, bool> DropOutgoing { get; set; } = _ => false;

        /// <summary>
        /// If false the Forward-TSN-Supported parameter is removed from outgoing INIT and INIT ACK
        /// chunks, as if this end did not support PR-SCTP.
        /// </summary>
        public bool AdvertiseForwardTsn { get; set; } = true;

        /// <summary>
        /// Every packet this transport was asked to send, including dropped ones.
        /// </summary>
        public ConcurrentQueue<SctpPacket> SentPackets { get; } = new ConcurrentQueue<SctpPacket>();

        public MockB2BSctpTransport(BlockingCollection<byte[]> output, BlockingCollection<byte[]> input)
        {
            _output = output;
            _input = input;
        }

        /// <summary>
        /// If set, an INIT is answered with this association's own tag and TSN, as
        /// <see cref="RTCSctpTransport"/> does, rather than with new random ones.
        /// </summary>
        public SctpAssociation SingleAssociation { get; set; }

        public void Listen()
        {
            while (!_exit)
            {
                if (_input.TryTake(out var buffer, 1000))
                {
                    Receive(SctpPacket.Parse(buffer, 0, buffer.Length));
                }
            }
        }

        /// <summary>
        /// Handles one packet from the other end, as <see cref="Listen"/> does for each it takes.
        /// </summary>
        public void Receive(SctpPacket pkt)
        {
            if (pkt.Chunks.Any(x => x.KnownType == SctpChunkType.INIT))
            {
                var initAckPacket = base.GetInitAck(pkt, null);
                var initAckBuffer = initAckPacket.GetBytes();
                Send(null, initAckBuffer, 0, initAckBuffer.Length);
            }
            else if (pkt.Chunks.Any(x => x.KnownType == SctpChunkType.COOKIE_ECHO))
            {
                var cookie = base.GetCookie(pkt);
                if (cookie.IsEmpty())
                {
                    throw new ApplicationException($"MockB2BSctpTransport gave itself an invalid INIT cookie.");
                }
                else
                {
                    OnCookieEcho?.Invoke(cookie);
                }
            }
            else
            {
                OnSctpPacket?.Invoke(pkt);
            }
        }

        protected override SctpTransportCookie GetInitAckCookie(
            ushort sourcePort,
            ushort destinationPort,
            uint remoteTag,
            uint remoteTSN,
            uint remoteARwnd,
            string remoteEndPoint,
            int lifeTimeExtension = 0)
        {
            var cookie = base.GetInitAckCookie(sourcePort, destinationPort, remoteTag, remoteTSN, remoteARwnd, remoteEndPoint, lifeTimeExtension);

            if (SingleAssociation != null)
            {
                cookie.Tag = SingleAssociation.VerificationTag;
                cookie.TSN = SingleAssociation.TSN;
            }

            return cookie;
        }

        public override void Send(string associationID, byte[] buffer, int offset, int length)
        {
            var copy = buffer.AsSpan(offset, length).ToArray();
            var pkt = SctpPacket.Parse(copy, 0, copy.Length);

            if (!AdvertiseForwardTsn && pkt.Chunks.Any(x => x is SctpInitChunk))
            {
                foreach (var initChunk in pkt.Chunks.OfType<SctpInitChunk>())
                {
                    initChunk.ForwardTSNSupported = false;
                }
                copy = pkt.GetBytes();
            }

            SentPackets.Enqueue(pkt);

            if (!DropOutgoing(pkt))
            {
                _output.Add(copy);
            }
        }

        public void Close()
        {
            _exit = true;
        }
    }
}
