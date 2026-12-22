//-----------------------------------------------------------------------------
// Filename: NetServicesUnitTest.cs
//
// Description: Unit tests for the NetServices class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 14 Nov 2019  Aaron Clauson   Created.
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
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Sys.UnitTests
{
    [Trait("Category", "unit")]
    public class NetServicesUnitTest
    {
        private static byte[] MAGIC_COOKIE = new byte[] { 0x41, 0x42, 0x41, 0x42, 0x41 };
        private static int TEST_RECEIVE_TIMEOUT_MILLISECONDS = 1000;

        /// <summary>
        /// The last port Windows assigns to a bind on port 0.
        /// </summary>
        private const int LAST_WINDOWS_PORT = 65534;

        private Microsoft.Extensions.Logging.ILogger logger = null;

        public NetServicesUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that a local IPv4 interface is matched against a destination address on the same network.
        /// </summary>
        [Fact]
        public void GetLocalIPAddressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var localAddress = NetServices.GetLocalAddressForRemote(IPAddress.Parse("192.168.11.48"));
            Assert.NotNull(localAddress);

            logger.LogDebug("Local address {localAddress}.", localAddress);
        }

        /// <summary>
        /// Tests that the loopback address is returned for a loopback destination.
        /// </summary>
        [Fact]
        public void GetLocalForLoopbackAddressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var localAddress = NetServices.GetLocalAddressForRemote(IPAddress.Loopback);
            Assert.Equal(IPAddress.Loopback, localAddress);

            logger.LogDebug("Local address {localAddress}.", localAddress);
        }

        /// <summary>
        /// Tests that the a local address is returned for an Internet destination.
        /// </summary>
        [Fact]
        public void GetLocalForInternetAdressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var localAddress = NetServices.GetLocalAddressForRemote(IPAddress.Parse("67.222.131.147"));
            Assert.NotNull(localAddress);

            logger.LogDebug("Local address {localAddress}.", localAddress);
        }

        /// <summary>
        /// Tests that the IPv6 loopback address is returned for an IPv6 loopback destination.
        /// </summary>
        [Fact]
        [Trait("Category", "IPv6")]
        public void GetLocalForIPv6LoopbackAddressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (Socket.OSSupportsIPv6)
            {
                var localAddress = NetServices.GetLocalAddressForRemote(IPAddress.IPv6Loopback);
                Assert.Equal(IPAddress.IPv6Loopback, localAddress);

                logger.LogDebug("Local address {localAddress}.", localAddress);
            }
            else
            {
                logger.LogDebug("Test skipped as OS does not support IPv6.");
            }
        }

        /// <summary>
        /// Tests that a local IPv6 interface is matched against a destination address on the same network.
        /// </summary>
        [Fact(Skip = "Failing, needs enhancment. The GetLocalAddressForRemote is not sophisticated to cope with VPN interfaces like Tailscale.")]
        [Trait("Category", "IPv6")]
        public void GetLocalIPv6AddressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (Socket.OSSupportsIPv6)
            {
                var ipv6LinkLocal = NetServices.LocalIPAddresses.Where(x => x.IsIPv6LinkLocal).FirstOrDefault();

                if (ipv6LinkLocal == null)
                {
                    logger.LogDebug("No IPv6 link local address available.");
                }
                else
                {
                    logger.LogDebug("IPv6 link local address for this host {ipv6LinkLocal}.", ipv6LinkLocal);

                    var localAddress = NetServices.GetLocalAddressForRemote(ipv6LinkLocal);

                    logger.LogDebug("Local address {localAddress}.", localAddress);

                    Assert.NotNull(localAddress);
                    Assert.Equal(ipv6LinkLocal, localAddress);
                }
            }
            else
            {
                logger.LogDebug("Test skipped as OS does not support IPv6.");
            }
        }

        /// <summary>
        /// Tests that the list of local IP addresses is returned.
        /// </summary>
        [Fact]
        public void GetAllLocalIPAddressesUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var localAddresses = NetServices.LocalIPAddresses;
            Assert.NotEmpty(localAddresses);

            foreach (var localAddress in localAddresses)
            {
                logger.LogDebug("Local address {localAddress}.", localAddress);
            }
        }

        /// <summary>
        /// Tests that the local address for accessing the Internet on this machine can be determined.
        /// </summary>
        [Fact]
        public void GetInternetAddressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var localInternetAddresses = NetServices.InternetDefaultAddress;
            Assert.NotNull(localInternetAddresses);

            logger.LogDebug("Local Internet address {localInternetAddresses}.", localInternetAddresses);
        }

        /// <summary>
        /// Tests that the local IPv6 address for accessing the Internet on this machine can be determined.
        /// </summary>
        [Fact]
        public void GetInternetIPv6AddressUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (Socket.OSSupportsIPv6)
            {
                var localInternetIPv6Address = NetServices.InternetDefaultIPv6Address;

                // This will be null if the OS has a link local IPv6 address but no public IPv6 address.
                //Assert.NotNull(localInternetIPv6Address);

                logger.LogDebug("Local Internet IPv6 address {localInternetIPv6Address}.", localInternetIPv6Address);
            }
            else
            {
                logger.LogDebug("Test skipped due to no OS IPv6 support.");
            }
        }

        /// <summary>
        /// Tests that RTP and control listeners can be created with a pseudo-random port assignment.
        /// </summary>
        [Fact]
        public void CreateRtpAndControlSocketsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Socket rtpSocket = null;
            Socket controlSocket = null;

            NetServices.CreateRtpSocket(true, null, 0, null, out rtpSocket, out controlSocket);

            Assert.NotNull(rtpSocket);
            Assert.NotNull(controlSocket);

            rtpSocket.Close();
            controlSocket.Close();
        }

        /// <summary>
        /// Tests that RTP and control listeners can be created with a pseudo-random port assignment
        /// on the wildcard IPv4 address.
        /// </summary>
        [Fact]
        public void CreateRtpAndControlSocketsOnIP4AnyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Socket rtpSocket = null;
            Socket controlSocket = null;

            NetServices.CreateRtpSocket(true, IPAddress.Any, 0, null, out rtpSocket, out controlSocket);

            Assert.NotNull(rtpSocket);
            Assert.NotNull(controlSocket);

            rtpSocket.Close();
            controlSocket.Close();
        }

        /// <summary>
        /// Tests that RTP and control listeners can be created with a pseudo-random port assignment
        /// on the wildcard IPv6 address.
        /// </summary>
        [Fact]
        public void CreateRtpAndControlSocketsOnIP6AnyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (Socket.OSSupportsIPv6)
            {
                Socket rtpSocket = null;
                Socket controlSocket = null;

                NetServices.CreateRtpSocket(true, IPAddress.IPv6Any, 0, null, out rtpSocket, out controlSocket);

                Assert.NotNull(rtpSocket);
                Assert.NotNull(controlSocket);

                rtpSocket.Close();
                controlSocket.Close();
            }
        }

        /// <summary>
        /// Tests that multiple RTP and control bound sockets can be created with correctly allocated
        /// port numbers.
        /// </summary>
        [Fact]
        public void CreateRtpAndControlMultipleSocketsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            List<Socket> sockets = new List<Socket>();

            for (int i = 0; i < 20; i++)
            {
                Socket rtpSocket = null;
                Socket controlSocket = null;

                NetServices.CreateRtpSocket(true, null, 0, null, out rtpSocket, out controlSocket);

                Assert.NotNull(rtpSocket);
                Assert.NotNull(controlSocket);
                Assert.True((rtpSocket.LocalEndPoint as IPEndPoint).Port % 2 == 0);
                Assert.False((controlSocket.LocalEndPoint as IPEndPoint).Port % 2 == 0);

                sockets.Add(rtpSocket);
                sockets.Add(controlSocket);
            }

            foreach (var socket in sockets)
            {
                socket.Close();
            }
        }

        /// <summary>
        /// Tests that RTP and control socket pairs can be created from many threads at the same moment,
        /// as an application placing or answering several calls at once does. Windows hands out ephemeral
        /// UDP ports from a sequential counter, so each caller's control port (RTP port + 1) is the next
        /// port the OS gives to whichever caller binds next. Before RTP socket pair creation was serialised,
        /// two callers could keep taking each other's control port until one ran out of bind attempts and
        /// threw "Failed to create and bind RTP socket".
        /// </summary>
        [Fact]
        public void CreateRtpAndControlSocketsConcurrentlyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int THREAD_COUNT = 20;
            const int ROUNDS = 100;

            for (int round = 0; round < ROUNDS; round++)
            {
                var rtpSockets = new Socket[THREAD_COUNT];
                var controlSockets = new Socket[THREAD_COUNT];
                var errors = new Exception[THREAD_COUNT];

                using (var barrier = new Barrier(THREAD_COUNT))
                {
                    var threads = Enumerable.Range(0, THREAD_COUNT).Select(i => new Thread(() =>
                    {
                        barrier.SignalAndWait();

                        try
                        {
                            NetServices.CreateRtpSocket(true, IPAddress.Loopback, 0, null, out rtpSockets[i], out controlSockets[i]);
                        }
                        catch (Exception excp)
                        {
                            errors[i] = excp;
                        }
                    })).ToList();

                    threads.ForEach(t => t.Start());
                    threads.ForEach(t => t.Join());
                }

                try
                {
                    var firstError = errors.FirstOrDefault(e => e != null);
                    Assert.True(firstError == null, $"Round {round}: {errors.Count(e => e != null)} of {THREAD_COUNT} concurrent RTP socket creations failed. {firstError?.Message}");

                    for (int i = 0; i < THREAD_COUNT; i++)
                    {
                        int rtpPort = (rtpSockets[i].LocalEndPoint as IPEndPoint).Port;
                        int controlPort = (controlSockets[i].LocalEndPoint as IPEndPoint).Port;

                        Assert.True(rtpPort % 2 == 0, $"RTP port {rtpPort} was not even.");
                        Assert.Equal(rtpPort + 1, controlPort);
                    }
                }
                finally
                {
                    foreach (var socket in rtpSockets.Concat(controlSockets))
                    {
                        socket?.Close();
                    }
                }
            }
        }

        /// <summary>
        /// Windows assigns the ports of binds on port 0 in order, from a counter shared by the whole machine, and the
        /// last is 65534. If that one is in use when the counter gets to it the bind fails with "the system lacked
        /// sufficient buffer space" (WSAENOBUFS). RTP sockets have even ports, so the one after 65533 took 65534 and
        /// the next RTP socket, or RTCPeerConnection, couldn't be created. Each case starts the counter at a different
        /// port just before the end.
        /// </summary>
        [Theory]
        [InlineData(65531)]
        [InlineData(65532)]
        [InlineData(65533)]
        [InlineData(65534)]
        public void CreateRtpSocketsAtTheEndOfTheWindowsPortRangeUnitTest(int nextPort)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                logger.LogDebug("Test skipped, only Windows assigns ports this way.");
                return;
            }

            if (BindUdpPort(LAST_WINDOWS_PORT) == 0 || !TryMoveWindowsPortCounter(nextPort))
            {
                logger.LogDebug("Test skipped, port {Port} is in use or the port range doesn't end there.", LAST_WINDOWS_PORT);
                return;
            }

            var sockets = new List<Socket>();

            try
            {
                for (int i = 0; i < 4; i++)
                {
                    NetServices.CreateRtpSocket(false, null, 0, null, out var rtpSocket, out _);
                    sockets.Add(rtpSocket);

                    Assert.NotEqual(LAST_WINDOWS_PORT, (rtpSocket.LocalEndPoint as IPEndPoint).Port);
                }
            }
            catch (SocketException excp) when (excp.SocketErrorCode == SocketError.NoBufferSpaceAvailable && BindUdpPort(LAST_WINDOWS_PORT) == 0)
            {
                // None of the sockets above has the port, that's been checked.
                logger.LogDebug("Test skipped, another process took port {Port} while it ran.", LAST_WINDOWS_PORT);
            }
            finally
            {
                sockets.ForEach(x => x.Close());
            }
        }

        /// <summary>
        /// Runs the check to determine whether the underlying OS supports dual mode
        /// sockets WITH packet info (needed to get remote end point). The only OS currently
        /// known not to is Mac OSX.
        /// </summary>
        [Fact]
        public void CheckSupportsDualModeIPv4PacketInfoUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                logger.LogDebug("Test skipped on macOSX.");
            }
            else
            {
                bool supports = NetServices.SupportsDualModeIPv4PacketInfo;

                logger.LogDebug("SupportsDualModeIPv4PacketInfo result for OS {OSDescription} is {supports}.", RuntimeInformation.OSDescription, supports);

                Assert.True(supports);
            }
        }

        /// <summary>
        /// Checks that when two sockets are bound on the same port but with different address specifiers.
        /// Workaround for bug: https://github.com/dotnet/runtime/issues/36618
        /// The behaviour for this test is different on Windows and Ubuntu:
        ///  - On Windows the IPv4 bound socket can receive the IPv6 one can't,
        ///  - On Ubuntu the duplicate bind causes an exception, which is the correct behaviour,
        ///  - On Mac this library does not create dual mode IPv6 sockets as they can be used
        ///    with the required "receive from" methods. Which means the attempt to receive
        ///    on a socket bound to [::] by sending to 127.0.0.1 fails but in this case because
        ///    it's not created as dual mode rather than because of the bug on Windows.
        /// </summary>
        [Fact]
        public void CheckCreateSocketFailsForInUseSocketUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (!Socket.OSSupportsIPv6)
            {
                logger.LogDebug("Test not executed as no IPv6 support.");
            }
            else
            {
                using var socket4Any = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket4Any.Bind(new IPEndPoint(IPAddress.Any, 0));
                IPEndPoint anyEP = socket4Any.LocalEndPoint as IPEndPoint;

                using var socketIP6Any = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                socketIP6Any.DualMode = true;

                // It will be useful to detect if this behaviour ever changes hence the different asserts for
                // the different Operating Systems.

                logger.LogDebug("Environment.OSVersion: {OSVersion}.", Environment.OSVersion);
                logger.LogDebug("Environment.OSVersion.Platform: {Platform}.", Environment.OSVersion.Platform);
                logger.LogDebug("RuntimeInformation.OSDescription: {OSDescription}.", RuntimeInformation.OSDescription);

                // Note Ubuntu on Windows Subsystem for Linux (WSL2) does NOT throw a binding exception and allows
                // the duplicate binding the same as Windows.
                // Use RuntimeInformation.IsOSPlatform for reliable OS detection across .NET versions.
                bool isLinuxNotWSL = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
                    !RuntimeInformation.OSDescription.Contains("Microsoft");  // WSL does not throw on duplicate bind attempt.
                
                if (isLinuxNotWSL)
                {
                    Assert.Throws<SocketException>(() => socketIP6Any.Bind(new IPEndPoint(IPAddress.IPv6Any, anyEP.Port)));
                }
                else
                {
                    // No exception on Windows, MacOS, or WSL.
                    socketIP6Any.Bind(new IPEndPoint(IPAddress.IPv6Any, anyEP.Port));

                    Assert.True(DoTestReceive(socket4Any, null));
                    Assert.False(DoTestReceive(socketIP6Any, null));
                }
            }
        }

        /// <summary>
        /// Checks that a bind attempt fails if the socket is already bound on IPv4 0.0.0.0 and an
        /// attempt is made to use the same port on IPv6 [::].
        ///
        /// This test should be excluded on MacOS (or any other OS that can't be used with dual mode IPv6 sockets 
        /// coupled with the "receivefrom" methods need to get packet information i.e get the sending socket).
        /// AC 10 Jun 2020.
        /// </summary>
        [Fact]
        public void CheckFailsOnDuplicateForIP4AnyThenIPv6AnyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                logger.LogDebug("Test skipped on macOSX.");
            }
            else if (Socket.OSSupportsIPv6 && NetServices.SupportsDualModeIPv4PacketInfo)
            {
                Socket rtpSocket = null;
                Socket controlSocket = null;

                NetServices.CreateRtpSocket(true, IPAddress.Any, 0, null, out rtpSocket, out controlSocket);

                Assert.NotNull(rtpSocket);
                Assert.NotNull(controlSocket);

                Assert.Throws<ApplicationException>(() => NetServices.CreateBoundUdpSocket((rtpSocket.LocalEndPoint as IPEndPoint).Port, IPAddress.IPv6Any, false, true));

                rtpSocket.Close();
                controlSocket.Close();
            }
            else
            {
                logger.LogDebug("Test skipped as IPv6 dual mode sockets are not in use on this OS.");
            }
        }

        /// <summary>
        /// Checks that a bind attempt fails if the socket is already bound on IPv6 [::] and an
        /// attempt is made to use the same port on IPv4 0.0.0.0.
        /// 
        /// This test should be excluded on MacOS (or any other OS that can't be used with dual mode IPv6 sockets 
        /// coupled with the "receivefrom" methods need to get packet information i.e get the sending socket).
        /// AC 10 Jun 2020.
        /// </summary>
        [Fact]
        public void CheckFailsOnDuplicateForIP6AnyThenIPv4AnyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                logger.LogDebug("Test skipped on macOSX.");
            }
            else if (Socket.OSSupportsIPv6 && NetServices.SupportsDualModeIPv4PacketInfo)
            {
                Socket rtpSocket = null;
                Socket controlSocket = null;

                NetServices.CreateRtpSocket(true, IPAddress.IPv6Any, 0, null, out rtpSocket, out controlSocket);

                Assert.NotNull(rtpSocket);
                Assert.NotNull(controlSocket);

                Assert.Throws<ApplicationException>(() => NetServices.CreateBoundUdpSocket((rtpSocket.LocalEndPoint as IPEndPoint).Port, IPAddress.Any));

                rtpSocket.Close();
                controlSocket.Close();
            }
            else
            {
                logger.LogDebug("Test skipped as IPv6 dual mode sockets are not in use on this OS.");
            }
        }

        /// <summary>
        /// Tests that the local IP addresses for a single interface can be obtained.
        /// </summary>
        [Fact]
        public void GetIPAddressesForInterfaceUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var localAddresses = NetServices.GetLocalAddressesOnInterface(null);
            Assert.NotEmpty(localAddresses);

            foreach (var localAddress in localAddresses)
            {
                logger.LogDebug("Local address {localAddress}.", localAddress);
            }
        }

        /// <summary>
        /// Moves the counter Windows assigns ports from, so that the next bind on port 0 gets the port. A bind with the
        /// SO_RANDOMIZE_PORT option gets a random port and leaves the counter there, so binds are made with it until
        /// one gets a port a little before, and then without it for the rest of the way.
        /// </summary>
        private static bool TryMoveWindowsPortCounter(int nextPort)
        {
            for (var timer = Stopwatch.StartNew(); timer.Elapsed < TimeSpan.FromSeconds(10);)
            {
                int port = BindUdpPort(0, isRandomized: true);

                while (port >= nextPort - 50 && port < nextPort - 1)
                {
                    port = BindUdpPort(0);
                }

                if (port == nextPort - 1)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Binds a UDP socket and closes it again.
        /// </summary>
        /// <returns>The port it had, or 0 if it couldn't be bound.</returns>
        private static int BindUdpPort(int port, bool isRandomized = false)
        {
            const int SO_RANDOMIZE_PORT = 0x3005;

            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

            if (isRandomized)
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, (SocketOptionName)SO_RANDOMIZE_PORT, 1);
            }

            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, port));
                return (socket.LocalEndPoint as IPEndPoint).Port;
            }
            catch (SocketException)
            {
                return 0;
            }
        }

        /// <summary>
        /// Checks that a bound socket is able to receive. The need for this test arose when it was found
        /// that Windows was allocating the same port if a bind was attempted on 0.0.0.0:0 and then [::]:0.
        /// Only one of the two sockets could then receive packets to the OS allocated port.
        /// This check is an attempt to work around the behaviour, see
        /// https://github.com/dotnet/runtime/issues/36618
        /// </summary>
        /// <param name="socket">The bound socket to check for a receive.</param>
        /// <param name="bindAddress">Optional. If the socket was bound to a single specific address
        /// this parameter needs to be set so the test can send to it. If not set the test will send to 
        /// the IPv4 loopback addresses.</param>
        /// <returns>True is the receive was successful and the socket is usable. False if not.</returns>
        private bool DoTestReceive(Socket socket, IPAddress bindAddress)
        {
            try
            {
                if (bindAddress != null)
                {
                    logger.LogDebug("DoTestReceive for {LocalEndPoint} and bind address {bindAddress}.", socket.LocalEndPoint, bindAddress);
                }
                else
                {
                    logger.LogDebug("DoTestReceive for {LocalEndPoint}.", socket.LocalEndPoint);
                }

                byte[] buffer = new byte[MAGIC_COOKIE.Length];
                ManualResetEvent mre = new ManualResetEvent(false);
                int bytesRead = 0;

                void endReceive(IAsyncResult ar)
                {
                    try
                    {
                        if (socket != null)
                        {
                            bytesRead = socket.EndReceive(ar);
                        }
                    }
                    catch (Exception) { }
                    mre.Set();
                };

                socket.BeginReceive(buffer, 0, buffer.Length, SocketFlags.None, endReceive, null);

                int sendToPort = (socket.LocalEndPoint as IPEndPoint).Port;

                IPAddress sendToAddress = bindAddress ?? IPAddress.Loopback;
                if (IPAddress.IPv6Any.Equals(sendToAddress))
                {
                    sendToAddress = IPAddress.IPv6Loopback;
                }
                else if (IPAddress.Any.Equals(sendToAddress))
                {
                    sendToAddress = IPAddress.Loopback;
                }

                IPEndPoint sendTo = new IPEndPoint(sendToAddress, sendToPort);
                socket.SendTo(MAGIC_COOKIE, sendTo);

                if (mre.WaitOne(TimeSpan.FromMilliseconds(TEST_RECEIVE_TIMEOUT_MILLISECONDS), false))
                {
                    // The receive worked. Check that the magic cookie was received.
                    if (bytesRead != MAGIC_COOKIE.Length)
                    {
                        logger.LogDebug("Bytes read was wrong length for magic cookie in DoTestReceive.");
                        return false;
                    }
                    else if (Encoding.ASCII.GetString(buffer) != Encoding.ASCII.GetString(MAGIC_COOKIE))
                    {
                        logger.LogDebug("The bytes read did not match the magic cookie in DoTestReceive.");
                        return false;
                    }
                    else
                    {
                        return true;
                    }
                }
                else
                {
                    logger.LogDebug("Timed out waiting for magic cookie in DoTestReceive.");
                    return false;
                }
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "DoTestReceive received failed with exception {ErrorMessage}", excp.Message);
                return false;
            }
        }
    }
}
