//-----------------------------------------------------------------------------
// Filename: PortRangeUnitTest.cs
//
// Description: Unit tests for the PortRange class.
//
// Author(s):
// Tobias Stähli
// 
// History:
// 6 Dec 2021  Tobias Stähli   Created.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.UnitTests.sys.net
{
    [Trait("Category", "unit")]
    public class PortRangeUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        /// <summary>
        /// Tests that the only free port of a range is found, however many others are in use before it.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CreateRtpSocketOnNearlyFullRangeUnitTest(bool shuffle)
        {
            // With this seed the first 25 ports of the shuffled range don't include the last one.
            var portRange = new PortRange(FirstTestPort, LastTestPort, shuffle, randomSeed: 1);
            var occupied = OccupyRange(portRange);

            try
            {
                int freePort = FreeLastPort(occupied);

                NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out Socket rtpSocket, out _);
                occupied.Add(rtpSocket);
                Assert.Equal(freePort, ((IPEndPoint)rtpSocket.LocalEndPoint).Port);

                Assert.Throws<ApplicationException>(() => NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out _, out _));
            }
            finally
            {
                occupied.ForEach(x => x.Close());
            }
        }

        /// <summary>
        /// Tests that a range found full isn't gone through again by the next calls, until the period is over.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CreateRtpSocketAfterRangeExhaustedUnitTest(bool isWithinPeriod)
        {
            var portRange = new PortRange(FirstTestPort, LastTestPort);
            var occupied = OccupyRange(portRange);
            var period = PortRange.ExhaustedPeriod;

            try
            {
                PortRange.ExhaustedPeriod = isWithinPeriod ? TimeSpan.FromMinutes(10) : TimeSpan.Zero;
                Assert.Throws<ApplicationException>(() => NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out _, out _));
                Assert.Equal(isWithinPeriod, portRange.IsRecentlyExhausted);

                int freePort = FreeLastPort(occupied);

                if (isWithinPeriod)
                {
                    Assert.Throws<ApplicationException>(() => NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out _, out _));
                }
                else
                {
                    NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out Socket rtpSocket, out _);
                    occupied.Add(rtpSocket);
                    Assert.Equal(freePort, ((IPEndPoint)rtpSocket.LocalEndPoint).Port);
                }
            }
            finally
            {
                PortRange.ExhaustedPeriod = period;
                occupied.ForEach(x => x.Close());
            }
        }

        /// <summary>
        /// Tests that going through a range stops at the time limit.
        /// </summary>
        [Fact]
        public void CreateRtpSocketStopsAtTimeLimitUnitTest()
        {
            var portRange = new PortRange(FirstTestPort, LastTestPort);
            var occupied = OccupyRange(portRange);
            var limit = NetServices.MaxPortRangeWalk;

            try
            {
                FreeLastPort(occupied);
                NetServices.MaxPortRangeWalk = TimeSpan.Zero;

                Assert.Throws<ApplicationException>(() => NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out _, out _));
                Assert.True(portRange.IsRecentlyExhausted);
            }
            finally
            {
                NetServices.MaxPortRangeWalk = limit;
                occupied.ForEach(x => x.Close());
            }
        }

        // Below the ports that Linux, macOS and Windows hand out, so that other tests don't get them.
        private const int FirstTestPort = 28000;
        private const int LastTestPort = 28199;

        /// <summary>
        /// Tests that the ports of a closed channel can be used again at once, even if the range was found full just before.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ClosedChannelFreesItsPortsUnitTest(bool isStarted)
        {
            var portRange = new PortRange(FirstTestPort, LastTestPort);
            var channels = new List<RTPChannel>();

            try
            {
                Assert.Throws<ApplicationException>(() =>
                {
                    while (channels.Count <= portRange.RtpPortCount)
                    {
                        channels.Add(new RTPChannel(true, IPAddress.Loopback, 0, portRange));
                    }
                });

                RTPChannel last = channels.Last();
                if (isStarted)
                {
                    last.Start();
                }
                last.Close(null);

                var next = new RTPChannel(true, IPAddress.Loopback, 0, portRange);
                channels.Add(next);
                Assert.Equal(last.RTPPort, next.RTPPort);
            }
            finally
            {
                channels.ForEach(x => x.Close(null));
            }
        }

        /// <summary>
        /// Tests that a port a channel has is passed over without an attempt to bind it, but only for the protocol and the
        /// address the channel has it on.
        /// </summary>
        [Fact]
        public void HeldPortIsPassedOverUnitTest()
        {
            var portRange = new PortRange(FirstTestPort, FirstTestPort + 1 + 2);
            using var channel = new RTPChannel(false, IPAddress.Loopback, 0, portRange);

            // With its socket closed the port could be bound, which shows that no attempt is made.
            channel.RtpSocket.Close();
            Assert.True(portRange.IsHeld(IPAddress.Loopback, channel.RTPPort));
            Assert.False(portRange.IsHeld(IPAddress.Any, channel.RTPPort));

            NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out Socket other, out _);
            using (other)
            {
                Assert.NotEqual(channel.RTPPort, ((IPEndPoint)other.LocalEndPoint).Port);
                Assert.Throws<ApplicationException>(() => NetServices.CreateRtpSocket(false, IPAddress.Loopback, 0, portRange, out _, out _));
            }

            var tcpPorts = new List<int>();
            for (int i = 0; i < portRange.RtpPortCount; i++)
            {
                NetServices.CreateRtpSocket(false, ProtocolType.Tcp, IPAddress.Loopback, 0, portRange, true, true, out Socket tcpSocket, out _);
                tcpPorts.Add(((IPEndPoint)tcpSocket.LocalEndPoint).Port);
                tcpSocket.Close();
            }
            Assert.Contains(channel.RTPPort, tcpPorts);
        }

        /// <summary>
        /// Tests that a channel that is never closed doesn't keep its port once it has been collected.
        /// </summary>
        [Fact]
        public void ChannelNeverClosedLosesItsPortUnitTest()
        {
            var portRange = new PortRange(FirstTestPort, LastTestPort);
            int port = CreateChannelAndForgetIt(portRange);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.False(portRange.IsHeld(IPAddress.Loopback, port));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int CreateChannelAndForgetIt(PortRange portRange)
        {
            var channel = new RTPChannel(false, IPAddress.Loopback, 0, portRange);
            Assert.True(portRange.IsHeld(IPAddress.Loopback, channel.RTPPort));
            return channel.RTPPort;
        }

        private static List<Socket> OccupyRange(PortRange portRange)
        {
            var occupied = new List<Socket>();

            for (int port = portRange.StartPort; port < portRange.EndPort; port += 2)
            {
                try
                {
                    occupied.Add(NetServices.CreateBoundUdpSocket(port, IPAddress.Loopback));
                }
                catch (ApplicationException) { } // Already in use by another process.
            }

            return occupied;
        }

        /// <summary>
        /// Frees the last port, the furthest from where a sequential range starts.
        /// </summary>
        private static int FreeLastPort(List<Socket> occupied)
        {
            Socket last = occupied.Last();
            int port = ((IPEndPoint)last.LocalEndPoint).Port;
            last.Close();
            return port;
        }

        public PortRangeUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests simple sequential port allocation
        /// </summary>
        [Fact]
        public void GetSequentialPortUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var portRange = new PortRange(6000, 6005);
            Assert.Equal(6000, portRange.GetNextPort());
            Assert.Equal(6002, portRange.GetNextPort());
            Assert.Equal(6004, portRange.GetNextPort());
            Assert.Equal(6000, portRange.GetNextPort());
            Assert.Equal(6002, portRange.GetNextPort());
        }

        /// <summary>
        /// Tests statistical distribution of shuffled port allocation
        /// </summary>
        [Fact]
        public void GetShuffledPortsEvenlyDistributedUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var portRange = new PortRange(6000, 6011, shuffle: true);
            var portCount = new Dictionary<int, int>();
            const int N = 50_000;
            const int startPort = 6000;
            const int endPort = 6011;
            const float atLeastXPercentPerPort = 0.9f;
            for (int i = 0; i < N; i++) { 
                var p = portRange.GetNextPort();
                if (!portCount.ContainsKey(p))
                {
                    portCount[p] = 1;
                }
                else
                {
                    portCount[p]++;
                }
            }
            var portAssignedCount = ((endPort + 1) - startPort) / 2;
            Assert.Equal(portCount.Count, portAssignedCount);
            for(int i = startPort; i<endPort; i += 2)
            {
                logger.LogTrace("shuffled PortRange Port {Port}: Actual Count:{ActualCount} Expected Count: {ExpectedCount} Acceptable Range: [{a}, {b}])", i, portCount[i], (N / portAssignedCount), (N / portAssignedCount) * atLeastXPercentPerPort, (N / portAssignedCount) * ((1.0 - atLeastXPercentPerPort) + 1));
                Assert.True(portCount.ContainsKey(i), $"Expected port {i} to be allocated at least once");
                Assert.True(portCount[i] > (N / portAssignedCount) * atLeastXPercentPerPort);
                Assert.True(portCount[i] < (N / portAssignedCount) * ((1.0 - atLeastXPercentPerPort) + 1));
            }            
        }
    }
}
