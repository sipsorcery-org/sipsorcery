//-----------------------------------------------------------------------------
// Filename: SIPTCPChannelUnitTest.cs
//
// Description: Unit tests for the SIPTCPChannel class.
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
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPTCPChannelUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPTCPChannelUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A TCP channel whose listening socket a test can kill or replace without closing the channel.
        /// </summary>
        private class ListenerTestTCPChannel : SIPTCPChannel
        {
            public ListenerTestTCPChannel() : base(new IPEndPoint(IPAddress.Loopback, 0))
            { }

            /// <summary>
            /// Closes the listening socket but not the channel, much as iOS does when it reclaims the sockets of
            /// a suspended app: from then on every accept fails at once.
            /// </summary>
            public void CloseListenerUnderneath()
            {
                m_channelSocket.Close();
            }

            /// <summary>
            /// Puts a new listening socket in place of the current one.
            /// </summary>
            /// <returns>The end point the new socket listens on.</returns>
            public IPEndPoint ReplaceListener()
            {
                var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                listener.Listen(10);
                m_channelSocket = listener;
                return listener.LocalEndPoint as IPEndPoint;
            }
        }

        private class NoDelayTestTCPChannel : SIPTCPChannel
        {
            public Socket AcceptedSocket { get; private set; }
            public Socket OutboundSocket { get; private set; }

            public NoDelayTestTCPChannel() : base(new IPEndPoint(IPAddress.Loopback, 0))
            { }

            protected override void OnAccept(SIPStreamConnection streamConnection)
            {
                AcceptedSocket = streamConnection.StreamSocket;
                base.OnAccept(streamConnection);
            }

            protected override Task<SocketError> OnClientConnect(SIPStreamConnection streamConnection, string certificateName)
            {
                OutboundSocket = streamConnection.StreamSocket;
                return base.OnClientConnect(streamConnection, certificateName);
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
        /// Tests that a channel whose listening socket is closed underneath it doesn't spin. Retried with no wait,
        /// a dead listener on an iPhone failed about 2.7 million accepts in 10 s.
        /// </summary>
        [Fact]
        public async Task ListenerClosedUnderneathBacksOffUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var channel = new ListenerTestTCPChannel();
            var failureCounts = new ConcurrentQueue<int>();
            bool badEventArguments = false;
            channel.AcceptFailed += (chan, excp, consecutiveFailures) =>
            {
                // An exception thrown from here would only be logged by the channel.
                badEventArguments |= chan != channel || excp == null;
                failureCounts.Enqueue(consecutiveFailures);
            };

            try
            {
                channel.CloseListenerUnderneath();

                Assert.True(await WaitForAsync(() => failureCounts.Count > 0, 5000), "No accept failure was reported.");

                await Task.Delay(1000);

                var counts = failureCounts.ToArray();
                logger.LogDebug("Accept failures in the first second: {Failures}.", counts.Length);

                // From the first failure: one retry at once, then waits of 5, 10, 20 ... 640 ms. About ten fit in a second.
                Assert.InRange(counts.Length, 2, 15);
                Assert.Equal(Enumerable.Range(1, counts.Length), counts);
                Assert.False(badEventArguments);
            }
            finally
            {
                channel.Close();
            }

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that a successful accept ends a run of failures, so the next failure is retried at once again,
        /// and that closing the channel ends the retries.
        /// </summary>
        [Fact]
        public async Task AcceptRecoversThenStopsOnCloseUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var channel = new ListenerTestTCPChannel();
            var failureCounts = new ConcurrentQueue<int>();
            channel.AcceptFailed += (chan, excp, consecutiveFailures) => failureCounts.Enqueue(consecutiveFailures);

            try
            {
                channel.CloseListenerUnderneath();

                Assert.True(await WaitForAsync(() => failureCounts.Count >= 3, 5000), "Accepts on the closed listener were not retried.");

                // The accept after the current wait goes to the new listener and succeeds.
                var listenerEndPoint = channel.ReplaceListener();

                using (var client = new TcpClient(AddressFamily.InterNetwork))
                {
                    await client.ConnectAsync(listenerEndPoint.Address, listenerEndPoint.Port);
                    var clientEndPoint = new SIPEndPoint(SIPProtocolsEnum.tcp, client.Client.LocalEndPoint as IPEndPoint);

                    Assert.True(await WaitForAsync(() => channel.HasConnection(clientEndPoint), 5000), "The connection to the new listener was not accepted.");
                }

                // The success started the count again: the next failure is the first of a new run.
                int failuresBefore = failureCounts.Count;
                channel.CloseListenerUnderneath();

                Assert.True(await WaitForAsync(() => failureCounts.Count > failuresBefore, 5000), "No accept failure was reported for the second listener.");
                Assert.Equal(1, failureCounts.ToArray()[failuresBefore]);
            }
            finally
            {
                channel.Close();
            }

            // Closing the channel cuts the wait short and ends the accepts. One failure may already have been on its way.
            int failuresAtClose = failureCounts.Count;
            await Task.Delay(AcceptRetryBackoff.MAX_DELAY_MILLISECONDS + 500);
            Assert.InRange(failureCounts.Count - failuresAtClose, 0, 1);

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public async Task AcceptedConnectionUsesNoDelayUnitTest()
        {
            var channel = new NoDelayTestTCPChannel();

            try
            {
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, channel.ListeningSIPEndPoint.Port);

                    Assert.True(await WaitForAsync(() => channel.AcceptedSocket != null, 5000));
                    Assert.True(channel.AcceptedSocket.NoDelay);
                }
            }
            finally
            {
                channel.Close();
            }
        }

        [Fact]
        public async Task OutboundConnectionUsesNoDelayUnitTest()
        {
            var channel = new NoDelayTestTCPChannel();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                var remoteEndPoint = (IPEndPoint)listener.LocalEndpoint;
                var sendResult = await channel.SendAsync(
                    new SIPEndPoint(SIPProtocolsEnum.tcp, remoteEndPoint),
                    new byte[] { 1 },
                    true,
                    null);

                Assert.Equal(SocketError.Success, sendResult);
                Assert.NotNull(channel.OutboundSocket);
                Assert.True(channel.OutboundSocket.NoDelay);
            }
            finally
            {
                listener.Stop();
                channel.Close();
            }
        }
    }
}
