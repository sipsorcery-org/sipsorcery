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

        public void Listen()
        {
            while (!_exit)
            {
                if (_input.TryTake(out var buffer, 1000))
                {
                    SctpPacket pkt = SctpPacket.Parse(buffer, 0, buffer.Length);

                    // Process packet.
                    if (pkt.Chunks.Any(x => x.KnownType == SctpChunkType.INIT))
                    {
                        var initAckPacket = base.GetInitAck(pkt, null);
                        var initAckBuffer = initAckPacket.GetBytes();
                        Send(null, initAckBuffer, 0, initAckBuffer.Length);
                    }
                    else if (pkt.Chunks.Any(x => x.KnownType == SctpChunkType.COOKIE_ECHO))
                    {
                        var cookieEcho = pkt.Chunks.Single(x => x.KnownType == SctpChunkType.COOKIE_ECHO);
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
            }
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
