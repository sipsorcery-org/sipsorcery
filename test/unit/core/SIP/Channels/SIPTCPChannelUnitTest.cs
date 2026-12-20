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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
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

        /// <summary>
        /// A TCP channel that keeps weak references to the socket and receive buffer of each connection it opens.
        /// </summary>
        private class WeakRefTestTCPChannel : SIPTCPChannel
        {
            public ConcurrentQueue<WeakReference> ConnectionRefs { get; } = new ConcurrentQueue<WeakReference>();

            public WeakRefTestTCPChannel() : base(new IPEndPoint(IPAddress.Loopback, 0))
            { }

            protected override Task<SocketError> OnClientConnect(SIPStreamConnection streamConnection, string certificateName)
            {
                ConnectionRefs.Enqueue(new WeakReference(streamConnection.StreamSocket));
                ConnectionRefs.Enqueue(new WeakReference(streamConnection.RecvSocketArgs.Buffer));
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

        /// <summary>
        /// After a change of network a connection is closed if the machine no longer has its address or, for
        /// one the channel opened, if the machine now reaches the far end from another address or not at all.
        /// An accepted connection whose address the machine still has is kept, as is one on the loopback or
        /// one whose addresses can't be told.
        /// </summary>
        [Fact]
        public void StaleConnectionReasonsUnitTest()
        {
            var wifi = IPAddress.Parse("192.168.1.20");
            var mobile = IPAddress.Parse("10.20.30.40");
            var server = IPAddress.Parse("203.0.113.5");
            Func<IPAddress, IPAddress> fromMobile = _ => mobile;
            Func<IPAddress, IPAddress> fromWifi = _ => wifi;
            Func<IPAddress, IPAddress> noRoute = _ => null;

            // The phone left the Wi-Fi network: its address has gone.
            Assert.Contains("no longer has", SIPTCPChannel.GetStaleReason(wifi, server, true, new[] { mobile }, fromMobile));
            Assert.Contains("no longer has", SIPTCPChannel.GetStaleReason(wifi, server, false, new[] { mobile }, fromMobile));

            // The Wi-Fi address is still there but the server is now reached over mobile data.
            Assert.Contains("now reaches", SIPTCPChannel.GetStaleReason(wifi, server, true, new[] { wifi, mobile }, fromMobile));
            Assert.Null(SIPTCPChannel.GetStaleReason(wifi, server, false, new[] { wifi, mobile }, fromMobile));

            // No route to the server at all.
            Assert.Contains("no route", SIPTCPChannel.GetStaleReason(wifi, server, true, new[] { wifi }, noRoute));

            // Nothing changed for the connection.
            Assert.Null(SIPTCPChannel.GetStaleReason(wifi, server, true, new[] { wifi, mobile }, fromWifi));

            // A dual mode socket's IPv4-mapped addresses are compared as IPv4 ones.
            Assert.Null(SIPTCPChannel.GetStaleReason(wifi.MapToIPv6(), server.MapToIPv6(), true, new[] { wifi },
                x => x.Equals(server) ? wifi.MapToIPv6() : null));

            // The loopback, and a connection whose addresses aren't known, are left alone.
            Assert.Null(SIPTCPChannel.GetStaleReason(IPAddress.Loopback, IPAddress.Loopback, true, new[] { mobile }, noRoute));
            Assert.Null(SIPTCPChannel.GetStaleReason(null, server, true, new[] { mobile }, fromMobile));
        }

        /// <summary>
        /// A change of network leaves a connection on a path the machine still has where it is.
        /// </summary>
        [Fact]
        public async Task NetworkChangedKeepsGoodConnectionUnitTest()
        {
            // The machine's own address, rather than the loopback, so the connection is checked.
            var address = NetServices.InternetDefaultAddress ?? IPAddress.Loopback;

            var transport = new SIPTransport();
            var channel = new SIPTCPChannel(new IPEndPoint(address, 0));
            transport.AddSIPChannel(channel);
            var listener = new TcpListener(address, 0);
            listener.Start();

            try
            {
                var remote = new SIPEndPoint(SIPProtocolsEnum.tcp, (IPEndPoint)listener.LocalEndpoint);
                Assert.Equal(SocketError.Success, await channel.SendAsync(remote, new byte[] { 1 }, true, null));
                Assert.True(channel.HasConnection(remote));

                Assert.Equal(0, transport.NetworkChanged());
                Assert.True(channel.HasConnection(remote));
            }
            finally
            {
                listener.Stop();
                transport.Shutdown();
            }
        }
        /// <summary>
        /// Issue 856: once a connection has closed, nothing the channel used for it is kept alive, not the buffers
        /// it sent, its receive buffer or its socket. On .NET Framework socket args that have been used stay pinned,
        /// with their buffer and socket, until they're disposed, so every send and every closed connection leaked.
        /// Newer .NET collects undisposed socket args anyway, so only a .NET Framework run can catch a regression.
        /// </summary>
        [Fact]
        public async Task ClosedConnectionIsCollectedUnitTest()
        {
            const int SEND_COUNT = 10;
            const int SEND_LENGTH = 1000;

            var channel = new WeakRefTestTCPChannel();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                var remote = new SIPEndPoint(SIPProtocolsEnum.tcp, (IPEndPoint)listener.LocalEndpoint);

                // The far end reads everything sent and then closes the connection.
                var serverTask = Task.Run(async () =>
                {
                    using (var client = await listener.AcceptTcpClientAsync())
                    {
                        var stream = client.GetStream();
                        var buffer = new byte[4096];
                        int total = 0;
                        int read;
                        while (total < SEND_COUNT * SEND_LENGTH && (read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            total += read;
                        }
                    }
                });

                var refs = new List<WeakReference>();
                for (int i = 0; i < SEND_COUNT; i++)
                {
                    Assert.Equal(SocketError.Success, await SendNewBufferAsync(channel, remote, SEND_LENGTH, refs));
                }

                Assert.Same(serverTask, await Task.WhenAny(serverTask, Task.Delay(5000)));
                Assert.True(await WaitForAsync(() => !channel.HasConnection(remote), 5000));

                refs.AddRange(channel.ConnectionRefs);
                Assert.Equal(SEND_COUNT + 2, refs.Count);

                // The channel lets go of the receive args just after it drops the connection, and a send completion
                // can still be running, so collect until everything has gone or the wait runs out.
                bool collected = await WaitForAsync(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    return refs.All(x => !x.IsAlive);
                }, 5000);

                Assert.True(collected, $"{refs.Count(x => x.IsAlive)} of the {refs.Count} send buffers, socket and receive buffer were still alive.");
            }
            finally
            {
                listener.Stop();
                channel.Close();
            }
        }

        /// <summary>
        /// Sends a new buffer, keeping only a weak reference to it. Not inlined so no local of the test holds the buffer.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Task<SocketError> SendNewBufferAsync(SIPTCPChannel channel, SIPEndPoint remote, int length, List<WeakReference> refs)
        {
            var buffer = new byte[length];
            refs.Add(new WeakReference(buffer));
            return channel.SendAsync(remote, buffer, true, null);
        }
    }
}
