//-----------------------------------------------------------------------------
// Filename: UdpReceiverFailingSocketUnitTest.cs
//
// Description: Unit tests for UdpReceiver on a socket whose receives fail at
// once, as they do once iOS has reclaimed a suspended app's sockets.
//
// History:
// 11 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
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
    public class UdpReceiverFailingSocketUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public UdpReceiverFailingSocketUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A receiver whose receives a test can make fail at once, standing in for a socket that has died.
        /// </summary>
        private class FailingReceiveUdpReceiver : UdpReceiver
        {
            public ReceiveFailureSimulator Simulator { get; } = new ReceiveFailureSimulator();

            public FailingReceiveUdpReceiver(Socket socket) : base(socket)
            { }

            internal override IAsyncResult BeginSocketReceive(ref EndPoint remoteEP, AsyncCallback callback)
            {
                return Simulator.TryBegin(callback, out var asyncResult) ? asyncResult : base.BeginSocketReceive(ref remoteEP, callback);
            }

            internal override int EndSocketReceive(IAsyncResult ar, ref EndPoint remoteEP)
            {
                Simulator.ThrowIfSimulated(ar);
                return base.EndSocketReceive(ar, ref remoteEP);
            }
        }

        private static Socket CreateLoopbackSocket()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }

        /// <summary>
        /// Starts the receive from a thread pool thread. The first receive runs on the stack of whoever starts it, and
        /// the test runner's thread can already be a couple of hundred frames deep, which would hide the shallow stack
        /// that the simulator checks for.
        /// </summary>
        private static Task StartReceiveAsync(UdpReceiver receiver)
        {
            return Task.Run(() => receiver.BeginReceiveFrom());
        }

        private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMilliseconds)
        {
            var timeout = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);

            while (!condition())
            {
                if (DateTime.UtcNow > timeout)
                {
                    return false;
                }

                await Task.Delay(10);
            }

            return true;
        }

        /// <summary>
        /// Tests that a receiver whose socket fails every receive at once neither recurses nor spins. On .NET 6 and
        /// later such a receive completes inside BeginReceiveFrom, and starting the next one from its callback nested
        /// a level deeper each time until the stack overflowed. After the first failure is retried at once, the waits
        /// double from 5 ms up to a second. The receive is held through the waits, so a sender's BeginReceiveFrom,
        /// as RTPChannel.Send makes whenever the receive looks stopped, doesn't start a second one. Older runtimes
        /// throw the failure from BeginReceiveFrom instead, which used to stop the receive until the next send.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ReceiveFailingAtOnceBacksOffUnitTest(bool beginThrows)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var receiver = new FailingReceiveUdpReceiver(CreateLoopbackSocket());
            var failureCounts = new ConcurrentQueue<int>();
            bool badEventArguments = false;
            receiver.OnReceiveFailed += (recv, excp, consecutiveFailures) =>
            {
                // An exception thrown from here would only be logged by the receiver.
                badEventArguments |= recv != receiver || (excp as SocketException)?.SocketErrorCode != SocketError.NotConnected;
                failureCounts.Enqueue(consecutiveFailures);
            };

            try
            {
                // ENOTCONN is what a receive on a socket that iOS has reclaimed fails with.
                receiver.Simulator.Fail(SocketError.NotConnected, -1, beginThrows);
                await StartReceiveAsync(receiver);

                Assert.True(await WaitForAsync(() => failureCounts.Count > 0, 5000), "No receive failure was reported.");

                var deadline = DateTime.UtcNow.AddMilliseconds(1000);
                while (DateTime.UtcNow < deadline)
                {
                    Assert.True(receiver.IsRunningReceive, "The receive was let go during the retries.");
                    receiver.BeginReceiveFrom();
                    await Task.Delay(20);
                }

                var counts = failureCounts.ToArray();
                logger.LogDebug("Receive failures in the first second: {Failures}.", counts.Length);

                // From the first failure: one retry at once, then waits of 5, 10, 20 ... 640 ms. About ten fit in a
                // second. A second receive would have shown up as a repeated count.
                Assert.InRange(counts.Length, 2, 15);
                Assert.Equal(Enumerable.Range(1, counts.Length), counts);
                Assert.Equal(1, receiver.Simulator.MaxNesting);
                Assert.InRange(receiver.Simulator.MaxStackFrames, 1, 200);
                Assert.False(badEventArguments);
            }
            finally
            {
                receiver.Close("test complete");
            }

            // Closing the receiver ends the receives once the current wait is over. One failure may already have
            // been on its way.
            int failuresAtClose = failureCounts.Count;
            await Task.Delay(1500);
            Assert.InRange(failureCounts.Count, failuresAtClose, failuresAtClose + 1);
            Assert.False(receiver.IsRunningReceive);

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that errors about a single datagram, here the ConnectionReset that Windows reports for an ICMP port
        /// unreachable, are not failures of the socket. Anyone can cause them, so they must not slow receiving down:
        /// a run of them is worked through at once, without nesting, doesn't fire OnReceiveFailed, and the next
        /// packet still arrives. Older runtimes throw them from BeginReceiveFrom, which used to stop the receive
        /// until the next send.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DatagramErrorsDontSlowReceivingUnitTest(bool beginThrows)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int resets = 200;

            var socket = CreateLoopbackSocket();
            var receiver = new FailingReceiveUdpReceiver(socket);
            int failuresReported = 0;
            receiver.OnReceiveFailed += (recv, excp, consecutiveFailures) => Interlocked.Increment(ref failuresReported);

            byte[] payload = new byte[] { 0x01, 0x02, 0x03 };
            int packetsReceived = 0;
            receiver.OnPacketReceived += (recv, localPort, remoteEP, packet) =>
            {
                if (packet.SequenceEqual(payload))
                {
                    Interlocked.Increment(ref packetsReceived);
                }
            };

            try
            {
                receiver.Simulator.Fail(SocketError.ConnectionReset, resets, beginThrows);
                await StartReceiveAsync(receiver);

                // With waits between them, as for other failures, 200 resets would take over three minutes.
                Assert.True(await WaitForAsync(() => receiver.Simulator.FailuresLeft == 0, 5000), "The resets were not worked through at once.");

                using (var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (packetsReceived == 0 && DateTime.UtcNow < deadline)
                    {
                        sender.SendTo(payload, socket.LocalEndPoint);
                        await WaitForAsync(() => packetsReceived > 0, 500);
                    }
                }

                Assert.True(packetsReceived > 0, "No packet was received after the resets.");
                Assert.Equal(resets, receiver.Simulator.Receives);
                Assert.Equal(0, failuresReported);
                Assert.Equal(1, receiver.Simulator.MaxNesting);
                // Each nested receive adds a few frames, so 200 of them would be hundreds deep.
                Assert.InRange(receiver.Simulator.MaxStackFrames, 1, 200);
            }
            finally
            {
                receiver.Close("test complete");
            }

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests a real socket that fails every receive at once: on Windows a UDP socket shut down for receiving fails
        /// each receive with WSAESHUTDOWN. Before the fix this overflowed the stack on .NET 6 and later, ending the
        /// test run, and stopped the receive on .NET Framework.
        /// </summary>
        [Fact]
        public async Task ShutDownSocketBacksOffUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // Linux and macOS don't fail receives on a UDP socket shut down for receiving, and Linux won't shut
                // down an unconnected one. The simulated failures above cover these platforms.
                logger.LogDebug("Test skipped, a shut down UDP socket only fails receives on Windows.");
                return;
            }

            var socket = CreateLoopbackSocket();
            socket.Shutdown(SocketShutdown.Receive);

            var receiver = new UdpReceiver(socket);
            var failureCounts = new ConcurrentQueue<int>();
            var errors = new ConcurrentQueue<SocketError?>();
            receiver.OnReceiveFailed += (recv, excp, consecutiveFailures) =>
            {
                errors.Enqueue((excp as SocketException)?.SocketErrorCode);
                failureCounts.Enqueue(consecutiveFailures);
            };

            try
            {
                receiver.BeginReceiveFrom();

                Assert.True(await WaitForAsync(() => failureCounts.Count > 0, 5000), "No receive failure was reported.");

                await Task.Delay(1000);

                var counts = failureCounts.ToArray();
                logger.LogDebug("Receive failures in the first second: {Failures}.", counts.Length);

                Assert.InRange(counts.Length, 2, 15);
                Assert.Equal(Enumerable.Range(1, counts.Length), counts);
                Assert.All(errors, error => Assert.Equal(SocketError.Shutdown, error));
                Assert.True(receiver.IsRunningReceive);
            }
            finally
            {
                receiver.Close("test complete");
            }

            logger.LogDebug("-----------------------------------------");
        }
    }
}
