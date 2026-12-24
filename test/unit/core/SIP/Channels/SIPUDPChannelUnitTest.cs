//-----------------------------------------------------------------------------
// Filename: SIPUDPChannelUnitTest.cs
//
// Description: Unit tests for the SIPUDPChannel class.
//
// History:
// 13 Oct 2020	Aaron Clauson	Created.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUDPChannelUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPUDPChannelUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A UDP channel whose receives a test can make fail at once, standing in for a socket that has died.
        /// </summary>
        private class FailingReceiveUDPChannel : SIPUDPChannel
        {
            public ReceiveFailureSimulator Simulator { get; } = new ReceiveFailureSimulator();

            public FailingReceiveUDPChannel() : base(new IPEndPoint(IPAddress.Loopback, 0))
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
        /// Sends datagrams to a channel's port until a condition holds, in case one is dropped.
        /// </summary>
        private static async Task<bool> SendUntilAsync(int port, byte[] payload, Func<bool> condition, int timeoutMilliseconds)
        {
            using (var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);

                while (DateTime.UtcNow < deadline)
                {
                    sender.SendTo(payload, new IPEndPoint(IPAddress.Loopback, port));

                    if (await WaitForAsync(condition, 500))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// Tests that a channel whose socket fails every receive at once neither recurses nor spins. On .NET 6 and
        /// later such a receive completes inside BeginReceiveFrom, and starting the next one from its callback nested
        /// a level deeper each time until the stack overflowed. On an iPhone, after iOS had reclaimed a suspended
        /// app's sockets, the receive ended in an OutOfMemoryException. After the first failure is retried at once,
        /// the waits double from 5 ms up to a second. Older runtimes throw the failure from BeginReceiveFrom instead,
        /// which used to stop the channel receiving for good.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ReceiveFailingAtOnceBacksOffUnitTest(bool beginThrows)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var channel = new FailingReceiveUDPChannel();
            var failureCounts = new ConcurrentQueue<int>();
            bool badEventArguments = false;
            channel.ReceiveFailed += (chan, excp, consecutiveFailures) =>
            {
                // An exception thrown from here would only be logged by the channel.
                badEventArguments |= chan != channel || (excp as SocketException)?.SocketErrorCode != SocketError.NotConnected;
                failureCounts.Enqueue(consecutiveFailures);
            };

            try
            {
                // ENOTCONN is what a receive on a socket that iOS has reclaimed fails with. The receive the channel
                // already has in progress on its real socket is completed by a datagram; every one after it fails.
                channel.Simulator.Fail(SocketError.NotConnected, -1, beginThrows);

                Assert.True(await SendUntilAsync(channel.Port, new byte[] { 0x00 }, () => failureCounts.Count > 0, 5000), "No receive failure was reported.");

                await Task.Delay(1000);

                var counts = failureCounts.ToArray();
                logger.LogDebug("Receive failures in the first second: {Failures}.", counts.Length);

                // From the first failure: one retry at once, then waits of 5, 10, 20 ... 640 ms. About ten fit in a second.
                Assert.InRange(counts.Length, 2, 15);
                Assert.Equal(Enumerable.Range(1, counts.Length), counts);
                Assert.Equal(1, channel.Simulator.MaxNesting);
                Assert.InRange(channel.Simulator.MaxStackFrames, 1, 200);
                Assert.False(badEventArguments);
            }
            finally
            {
                channel.Close();
            }

            // Closing the channel cuts the wait short and ends the receives. One failure may already have been on its way.
            int failuresAtClose = failureCounts.Count;
            await Task.Delay(1500);
            Assert.InRange(failureCounts.Count, failuresAtClose, failuresAtClose + 1);

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that errors about a single datagram, here the ConnectionReset that Windows reports for an ICMP port
        /// unreachable, are not failures of the socket. Anyone can cause them, so they must not slow receiving down:
        /// a run of them is worked through at once, without nesting, doesn't raise ReceiveFailed, and the next
        /// datagram still arrives. Older runtimes throw them from BeginReceiveFrom, which used to stop the channel
        /// receiving for good.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DatagramErrorsDontSlowReceivingUnitTest(bool beginThrows)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int resets = 200;

            var channel = new FailingReceiveUDPChannel();
            int failuresReported = 0;
            channel.ReceiveFailed += (chan, excp, consecutiveFailures) => Interlocked.Increment(ref failuresReported);

            byte[] payload = Encoding.UTF8.GetBytes("after the resets");
            int payloadsReceived = 0;
            channel.SIPMessageReceived = (chan, localEP, remoteEP, buffer) =>
            {
                if (buffer.SequenceEqual(payload))
                {
                    Interlocked.Increment(ref payloadsReceived);
                }
                return Task.CompletedTask;
            };

            try
            {
                channel.Simulator.Fail(SocketError.ConnectionReset, resets, beginThrows);

                // With waits between them, as for other failures, 200 resets would take over three minutes.
                Assert.True(await SendUntilAsync(channel.Port, new byte[] { 0x00 }, () => channel.Simulator.FailuresLeft == 0, 5000), "The resets were not worked through at once.");
                Assert.True(await SendUntilAsync(channel.Port, payload, () => payloadsReceived > 0, 5000), "No datagram was received after the resets.");

                Assert.Equal(resets, channel.Simulator.Receives);
                Assert.Equal(0, failuresReported);
                Assert.Equal(1, channel.Simulator.MaxNesting);
                // Each nested receive adds a few frames, so 200 of them would be hundreds deep.
                Assert.InRange(channel.Simulator.MaxStackFrames, 1, 200);
            }
            finally
            {
                channel.Close();
            }

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that a backlog of datagrams on a real socket doesn't nest receives on the stack. On .NET 6 and later
        /// a receive whose datagram is already waiting completes inside BeginReceiveFrom. Starting the next from its
        /// callback nested a level deeper per datagram, and a backlog of a few thousand overflowed the stack.
        /// </summary>
        [Fact]
        public async Task ReceiveBacklogDoesNotNestUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int backlog = 2000;

            var channel = new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, 0));
            using var release = new ManualResetEventSlim();
            int received = 0;
            int maxFrames = 0;
            channel.SIPMessageReceived = (chan, localEP, remoteEP, buffer) =>
            {
                // There's only one receive at a time, so no need to guard maxFrames.
                maxFrames = Math.Max(maxFrames, new StackTrace().FrameCount);

                if (Interlocked.Increment(ref received) == 1)
                {
                    // Hold the receive so that the rest of the datagrams queue up behind it.
                    release.Wait(5000);
                }
                return Task.CompletedTask;
            };

            try
            {
                Assert.True(await SendUntilAsync(channel.Port, new byte[] { 0x00 }, () => received > 0, 5000), "The first datagram was not received.");

                using (var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    var dst = new IPEndPoint(IPAddress.Loopback, channel.Port);
                    for (int i = 0; i < backlog; i++)
                    {
                        sender.SendTo(BitConverter.GetBytes(i), dst);
                    }
                }

                release.Set();

                // The first of the backlog, before waiting for the rest to stop coming: on a macOS runner none of
                // it had come in by the end of the first 250 ms wait below, and the test stopped there.
                var firstOfBacklog = DateTime.Now.AddSeconds(5);
                while (received < 2 && DateTime.Now < firstOfBacklog)
                {
                    await Task.Delay(50);
                }

                // Some of the backlog may not fit in the socket's receive buffer.
                int last;
                do
                {
                    last = received;
                    await Task.Delay(250);
                }
                while (received != last);

                logger.LogDebug("Received {Received} of {Backlog} queued datagrams, deepest stack {MaxFrames} frames.", received - 1, backlog, maxFrames);

                Assert.True(received > 100, $"Only {received - 1} of the queued datagrams were received.");
                // Each nested receive adds several frames, so a backlog of hundreds would be thousands deep.
                Assert.InRange(maxFrames, 1, 200);
            }
            finally
            {
                release.Set();
                channel.Close();
            }

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that a burst of requests that arrives while the channel is busy with another waits in the socket's
        /// receive buffer. Linux's default holds about 90 of these and drops the rest.
        /// </summary>
        [Fact]
        public async Task BurstWhileBusyIsReceivedUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int burst = 140;

            var channel = new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, 0));
            using var release = new ManualResetEventSlim();
            int busy = 0;
            int received = 0;
            channel.SIPMessageReceived = (chan, localEP, remoteEP, buffer) =>
            {
                if (buffer.Length == 1)
                {
                    Interlocked.Exchange(ref busy, 1);
                    release.Wait(5000);
                }
                else
                {
                    Interlocked.Increment(ref received);
                }
                return Task.CompletedTask;
            };

            try
            {
                Assert.True(await SendUntilAsync(channel.Port, new byte[] { 0x00 }, () => busy == 1, 5000), "The first datagram was not received.");

                using (var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    var dst = new IPEndPoint(IPAddress.Loopback, channel.Port);
                    var request = new byte[1000];
                    for (int i = 0; i < burst; i++)
                    {
                        sender.SendTo(request, dst);
                    }
                }

                release.Set();

                await WaitForAsync(() => received == burst, 5000);
                Assert.Equal(burst, received);
            }
            finally
            {
                release.Set();
                channel.Close();
            }

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that creating a new SIP UDP channel works correctly.
        /// </summary>
        [Fact]
        public void CreateChannelUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var udpChan = new SIPUDPChannel(IPAddress.Any, 0);

            logger.LogDebug("Listening end point {ListeningSIPEndPoint}.", udpChan.ListeningSIPEndPoint);

            udpChan.Close();

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that two SIP UDP channels can communicate.
        /// </summary>
        [Fact]
        public async Task InterChannelCommsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var udpChan1 = new SIPUDPChannel(IPAddress.Any, 0);
            logger.LogDebug("Listening end point {ListeningSIPEndPoint}.", udpChan1.ListeningSIPEndPoint);
            var udpChan2 = new SIPUDPChannel(IPAddress.Any, 0);
            logger.LogDebug("Listening end point {ListeningSIPEndPoint}.", udpChan2.ListeningSIPEndPoint);

            TaskCompletionSource<bool> gotMessage = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            SIPEndPoint receivedFromEP = null;
            SIPEndPoint receivedOnEP = null;
            udpChan2.SIPMessageReceived = (SIPChannel sipChannel, SIPEndPoint localSIPEndPoint, SIPEndPoint remoteEndPoint, byte[] buffer) =>
            {
                logger.LogDebug("SIP message received from {remoteEndPoint}.", remoteEndPoint);
                logger.LogDebug("SIP message received on {localSIPEndPoint}.", localSIPEndPoint);
                logger.LogDebug("{Buffer}", Encoding.UTF8.GetString(buffer));

                receivedFromEP = remoteEndPoint;
                receivedOnEP = localSIPEndPoint;
                // TrySet because the send is retried and more than one copy of the request may arrive.
                gotMessage.TrySetResult(true);
                return Task.CompletedTask;
            };

            var dstEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Loopback, udpChan2.Port);
            var optionsReq = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, new SIPURI(SIPSchemesEnum.sip, dstEndPoint));

            logger.LogDebug("Attempting to send OPTIONS request to {dstEndPoint}.", dstEndPoint);

            // UDP delivery is not guaranteed, even on loopback a datagram can be dropped under
            // buffer pressure, and a single 1 second wait is not reliable on a loaded CI agent.
            // Retry the send periodically until the message arrives or an overall deadline expires.
            bool received = false;
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                await udpChan1.SendAsync(dstEndPoint, Encoding.UTF8.GetBytes(optionsReq.ToString()), false, null);

                var completed = await Task.WhenAny(gotMessage.Task, Task.Delay(500));
                if (completed == gotMessage.Task)
                {
                    received = true;
                    break;
                }

                logger.LogDebug("No message received after {Elapsed:0.##}s, resending.", deadline.Elapsed.TotalSeconds);
            }

            Assert.True(received, "Timeout waiting for message to be received.");

            logger.LogDebug("Message received successfully.");

            Assert.True(await gotMessage.Task);
            Assert.NotNull(receivedFromEP);
            Assert.NotNull(receivedOnEP);
            Assert.Equal(IPAddress.Loopback, receivedFromEP.Address);
            Assert.Equal(IPAddress.Any, receivedOnEP.Address);

            udpChan1.Close();
            udpChan2.Close();

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that getting a default contact URI for a SIP channel works correctly.
        /// </summary>
        [Fact]
        public void GetDefaultContactURIUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var udpChan = new SIPUDPChannel(IPAddress.Any, 0);

            logger.LogDebug("Listening end point {ListeningSIPEndPoint}.", udpChan.ListeningSIPEndPoint);

            var contactURI = udpChan.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(udpChan.SIPProtocol, SIPChannel.InternetDefaultAddress, 0));

            Assert.NotNull(contactURI);

            logger.LogDebug("Contact URI: {contactURI}.", contactURI);

            udpChan.Close();

            logger.LogDebug("-----------------------------------------");
        }
    }
}
