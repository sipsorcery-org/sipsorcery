// ============================================================================
// FileName: NetServices.cs
//
// Description:
// Contains wrappers to access the functionality of the underlying operating
// system.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 26 Dec 2005	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// ============================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Sys
{
    /// <summary>
    /// Helper class to provide network services.
    /// </summary>
    public class NetServices
    {
        /// <summary>
        /// On Windows, stops ICMP "port unreachable" errors being delivered to a UDP socket. Without
        /// this, sending a datagram to a port that is not listening makes the socket's next receive
        /// fail with SocketException (ConnectionReset), which receive loops tend to treat as fatal.
        /// Does nothing on other platforms, which do not report ICMP errors on unconnected UDP sockets.
        /// </summary>
        /// <param name="socket">A UDP socket.</param>
        public static void DisableUdpConnectionReset(Socket socket)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return;
            }

            const int SIO_UDP_CONNRESET = -1744830452;

            try
            {
                socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch (SocketException excp)
            {
                logger.LogWarning(excp, "Unable to disable UDP connection reset handling on {LocalEndPoint}. Continuing with the socket.", socket.LocalEndPoint);
            }
            catch (NotSupportedException excp)
            {
                logger.LogWarning(excp, "Disabling UDP connection reset handling is not supported on {LocalEndPoint}. Continuing with the socket.", socket.LocalEndPoint);
            }
        }

        /// <summary>
        /// The receive buffer asked for on RTP and SIP UDP sockets. A burst of datagrams waits there while the receiver
        /// is busy; with the system's default, 64 KB on Windows and about 200 KB on Linux, more of it is dropped.
        /// </summary>
        internal const int UDP_RECEIVE_BUFFER_SIZE = 1000000;
        private const int RTP_SEND_BUFFER_SIZE = 1000000;

        /// <summary>
        /// The maximum number of re-attempts that will be made when trying to bind a UDP socket.
        /// </summary>
        private const int MAXIMUM_UDP_PORT_BIND_ATTEMPTS = 25;

        /// <summary>
        /// The last port Windows assigns to a bind on port 0. It assigns them in order, from a counter shared by the
        /// whole machine, and goes back to the start of the dynamic port range after this one: it never assigns 65535.
        /// But if this port is in use when the counter gets to it, Windows goes on to 65535 and the bind fails with
        /// WSAENOBUFS (10055, "the system lacked sufficient buffer space"), however many ports are free. That's any
        /// process's bind on port 0, once each time round, for as long as a socket has this port.
        /// </summary>
        private const int WINDOWS_LAST_ASSIGNED_PORT = IPEndPoint.MaxPort - 1;

        /// <summary>
        /// The longest time to spend going through a port range for a free port, once the ports it handed out were all in use.
        /// </summary>
        internal static TimeSpan MaxPortRangeWalk = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// The longest random pause before retrying an OS-assigned RTP and control socket pair that failed to bind.
        /// </summary>
        private const int MAXIMUM_RTP_BIND_RETRY_BACKOFF_MILLISECONDS = 50;

        /// <summary>
        /// Serialises each RTP and control socket allocation attempt in <see cref="CreateRtpSocket(bool, ProtocolType, IPAddress, int, PortRange, bool, bool, out Socket, out Socket)"/>
        /// so that callers in this process don't take each other's control port.
        /// </summary>
        private static readonly object _rtpSocketAllocationLock = new object();

        /// <summary>
        /// IP address to use when getting default IP address from OS.
        /// No connection is established.
        /// </summary>
        private const string INTERNET_IPADDRESS = "8.8.8.8";

        /// <summary>
        /// IP address to use when getting default IPv6 address from OS.
        /// No connection is established.
        /// </summary>
        private const string INTERNET_IPv6ADDRESS = "2001:4860:4860::8888";

        /// <summary>
        /// Port to use when doing a Udp.Connect to determine local IP
        /// address (port 0 does not work on MacOS).
        /// </summary>
        private const int NETWORK_TEST_PORT = 5060;

        /// <summary>
        /// The amount of time to leave the result of a local IP address
        /// determination in the cache.
        /// </summary>
        private const int LOCAL_ADDRESS_CACHE_LIFETIME_SECONDS = 300;

        private static readonly ILogger logger = LogFactory.CreateLogger<NetServices>();

        /// <summary>
        /// Doing the same check as here https://github.com/dotnet/corefx/blob/e99ec129cfd594d53f4390bf97d1d736cff6f860/src/System.Net.Sockets/src/System/Net/Sockets/SocketPal.Unix.cs#L19.
        /// Which is checking if a dual mode socket can use the *ReceiveFrom* methods in order to
        /// be able to get the remote destination end point.
        /// To date the only case this has cropped up for is Mac OS as per https://github.com/sipsorcery/sipsorcery/issues/207.
        /// </summary>
        private static bool? _supportsDualModeIPv4PacketInfo = null;
        public static bool SupportsDualModeIPv4PacketInfo
        {
            get
            {
                if (!_supportsDualModeIPv4PacketInfo.HasValue)
                {
                    try
                    {
                        _supportsDualModeIPv4PacketInfo = DoCheckSupportsDualModeIPv4PacketInfo();
                    }
                    catch
                    {
                        _supportsDualModeIPv4PacketInfo = false;
                    }
                }

                return _supportsDualModeIPv4PacketInfo.Value;
            }
        }

        /// <summary>
        /// A lookup collection to cache the local IP address for a destination address. The collection will cache results of
        /// asking the Operating System which local address to use for a destination address. The cache saves a relatively 
        /// expensive call to create a socket and ask the OS for a route lookup.
        /// </summary>
        private static ConcurrentDictionary<IPAddress, Tuple<IPAddress, DateTime>> m_localAddressTable =
            new ConcurrentDictionary<IPAddress, Tuple<IPAddress, DateTime>>();

        static NetServices()
        {
            try
            {
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            }
            catch (PlatformNotSupportedException ex)
            {
                // Some runtimes (notably Unity's Windows-shipped Mono, see
                // issue #1614) implement the NetworkChange type but throw
                // when anything subscribes. Without this guard the static
                // ctor — and therefore the first RTCPeerConnection() — fails
                // with TypeInitializationException. The behavioural cost is
                // that m_localAddressTable will not be invalidated when
                // adapters come and go on those runtimes; entries stay
                // cached for the process lifetime.
                logger.LogWarning(ex, "NetworkChange.NetworkAddressChanged is not supported on this runtime; the local-address cache will not auto-invalidate on adapter changes.");
            }
        }

        private static void OnNetworkAddressChanged(object sender, EventArgs e) => NetworkChanged();

        /// <summary>
        /// Forgets the local addresses worked out before: this machine's addresses, the ones it reaches
        /// the internet from, and the one it uses for each destination. They're worked out again when
        /// next asked for. Done by itself when the runtime reports a change of network address
        /// (<see cref="NetworkChange.NetworkAddressChanged"/>). An application calls it where the runtime
        /// doesn't report one but it learns of one another way: on iOS, from the Network framework's
        /// path monitor. Otherwise the address a SIP header or an SDP offer is given, and an ICE agent's
        /// host candidates, can be those of a network the machine has left.
        /// </summary>
        public static void NetworkChanged()
        {
            m_localAddressTable.Clear();
            _localIPAddresses = null;
            _internetDefaultAddress = null;
            _internetDefaultIPv6Address = null;
        }

        /// <summary>
        /// The list of IP addresses that this machine can use.
        /// </summary>
        public static List<IPAddress> LocalIPAddresses
        {
            get
            {
                if (_localIPAddresses == null)
                {
                    _localIPAddresses = NetServices.GetAllLocalIPAddresses();
                }

                return _localIPAddresses;

                // Using this call seems to be the recommended way to get the local IP addresses.
                // https://docs.microsoft.com/en-us/dotnet/api/system.net.dns.gethostaddresses?view=netcore-3.1
                // Unfortunately this does not work on WSL2 prior to .net5.0 see https://github.com/dotnet/runtime/issues/37785
                //return Dns.GetHostAddresses(string.Empty).ToList();
            }
        }
        private static List<IPAddress> _localIPAddresses = null;

        /// <summary>
        /// The local IP address this machine uses to communicate with the Internet.
        /// </summary>
        public static IPAddress InternetDefaultAddress
        {
            get
            {
                if (_internetDefaultAddress == null)
                {
                    _internetDefaultAddress = GetLocalAddressForInternet();
                }

                return _internetDefaultAddress;
            }
        }
        private static IPAddress _internetDefaultAddress = null;

        /// <summary>
        /// The local IPv6 address this machine uses to communicate with the Internet.
        /// </summary>
        public static IPAddress InternetDefaultIPv6Address
        {
            get
            {
                if (_internetDefaultIPv6Address == null)
                {
                    _internetDefaultIPv6Address = GetLocalIPv6AddressForInternet();
                }

                return _internetDefaultIPv6Address;
            }
        }
        private static IPAddress _internetDefaultIPv6Address = null;

        /// <summary>
        /// Checks whether an IP address can be used on the underlying System.
        /// </summary>
        /// <param name="bindAddress">The bind address to use.</param>
        private static void CheckBindAddressAndThrow(IPAddress bindAddress)
        {
            if (bindAddress != null && bindAddress.AddressFamily == AddressFamily.InterNetworkV6 && !Socket.OSSupportsIPv6)
            {
                throw new ApplicationException("A UDP socket cannot be created on an IPv6 address due to lack of OS support.");
            }
            else if (bindAddress != null && bindAddress.AddressFamily == AddressFamily.InterNetwork && !Socket.OSSupportsIPv4)
            {
                throw new ApplicationException("A UDP socket cannot be created on an IPv4 address due to lack of OS support.");
            }
        }

        /// <summary>
        /// Attempts to create and bind a UDP socket. The socket is always created with the ExclusiveAddressUse socket option
        /// set to accommodate a Windows 10 .Net Core socket bug where the same port can be bound to two different
        /// sockets, see https://github.com/dotnet/runtime/issues/36618.
        /// </summary>
        /// <param name="port">The port to attempt to bind on. Set to 0 to request the underlying OS to select a port.</param>
        /// <param name="bindAddress">Optional. If specified the UDP socket will attempt to bind using this specific address.
        /// If not specified the broadest possible address will be chosen. Either IPAddress.Any or IPAddress.IPv6Any.</param>
        /// <param name="requireEvenPort">If true the method will only return successfully if it is able to bind on an
        /// even numbered port.</param>
        /// <param name="useDualMode">If true then IPv6 sockets will be created as dual mode IPv4/IPv6 on supporting systems.</param>
        /// <returns>A bound socket if successful or throws an ApplicationException if unable to bind.</returns>
        public static Socket CreateBoundUdpSocket(int port, IPAddress bindAddress, bool requireEvenPort = false, bool useDualMode = true)
        {
            return CreateBoundSocket(port, bindAddress, ProtocolType.Udp, requireEvenPort, useDualMode);
        }

        /// <summary>
        /// Attempts to create and bind a TCP socket. The socket is always created with the ExclusiveAddressUse socket option
        /// set to accommodate a Windows 10 .Net Core socket bug where the same port can be bound to two different
        /// sockets, see https://github.com/dotnet/runtime/issues/36618.
        /// </summary>
        /// <param name="port">The port to attempt to bind on. Set to 0 to request the underlying OS to select a port.</param>
        /// <param name="bindAddress">Optional. If specified the TCP socket will attempt to bind using this specific address.
        /// If not specified the broadest possible address will be chosen. Either IPAddress.Any or IPAddress.IPv6Any.</param>
        /// <param name="requireEvenPort">If true the method will only return successfully if it is able to bind on an
        /// even numbered port.</param>
        /// <param name="useDualMode">If true then IPv6 sockets will be created as dual mode IPv4/IPv6 on supporting systems.</param>
        /// <returns>A bound socket if successful or throws an ApplicationException if unable to bind.</returns>
        public static Socket CreateBoundTcpSocket(int port, IPAddress bindAddress, bool requireEvenPort = false, bool useDualMode = true)
        {
            return CreateBoundSocket(port, bindAddress, ProtocolType.Tcp, requireEvenPort, useDualMode);
        }

        /// <summary>
        /// Attempts to create and bind a socket with defined protocol. The socket is always created with the ExclusiveAddressUse socket option
        /// set to accommodate a Windows 10 .Net Core socket bug where the same port can be bound to two different
        /// sockets, see https://github.com/dotnet/runtime/issues/36618.
        /// </summary>
        /// <param name="port">The port to attempt to bind on. Set to 0 to request the underlying OS to select a port.</param>
        /// <param name="bindAddress">Optional. If specified the socket will attempt to bind using this specific address.
        /// If not specified the broadest possible address will be chosen. Either IPAddress.Any or IPAddress.IPv6Any.</param>
        /// <param name="protocolType">Optional. If specified the socket procotol</param>
        /// <param name="requireEvenPort">If true the method will only return successfully if it is able to bind on an
        /// even numbered port.</param>
        /// <param name="useDualMode">If true then IPv6 sockets will be created as dual mode IPv4/IPv6 on supporting systems.</param>
        /// <returns>A bound socket if successful or throws an ApplicationException if unable to bind.</returns>
        public static Socket CreateBoundSocket(int port, IPAddress bindAddress, ProtocolType protocolType, bool requireEvenPort = false, bool useDualMode = true)
            => CreateBoundSocket(port, bindAddress, protocolType, requireEvenPort, useDualMode, LogLevel.Warning);

        /// <param name="portInUseLevel">The level to log a port that is in use at: an application that asked for that port has
        /// to know, but a port range is full of them.</param>
        private static Socket CreateBoundSocket(int port, IPAddress bindAddress, ProtocolType protocolType, bool requireEvenPort, bool useDualMode, LogLevel portInUseLevel)
        {
            if (requireEvenPort && port != 0 && port % 2 != 0)
            {
                throw new ArgumentException("Cannot specify both require even port and a specific non-even port to bind on. Set port to 0.");
            }

            if (bindAddress == null)
            {
                bindAddress = (Socket.OSSupportsIPv6 && SupportsDualModeIPv4PacketInfo) ? IPAddress.IPv6Any : IPAddress.Any;
            }

            IPEndPoint logEp = new IPEndPoint(bindAddress, port);
            logger.LogDebug("CreateBoundSocket attempting to create and bind socket(s) on {logEp} using protocol {protocolType}.", logEp, protocolType);

            CheckBindAddressAndThrow(bindAddress);

            int bindAttempts = 0;
            AddressFamily addressFamily = bindAddress.AddressFamily;
            bool success = false;
            Socket socket = null;

            while (bindAttempts < MAXIMUM_UDP_PORT_BIND_ATTEMPTS)
            {
                try
                {
                    socket = CreateSocket(addressFamily, protocolType, useDualMode);
                    BindSocket(socket, bindAddress, port);
                    int boundPort = (socket.LocalEndPoint as IPEndPoint).Port;

                    if (requireEvenPort && boundPort % 2 != 0 && boundPort == IPEndPoint.MaxPort)
                    {
                        logger.LogDebug("CreateBoundSocket even port required, closing socket on {LocalEndPoint}, max port reached request new bind.", socket.LocalEndPoint);
                        success = false;
                    }
                    else if (port == 0 && IsWindowsLastAssignedPort(requireEvenPort && boundPort % 2 != 0 ? boundPort + 1 : boundPort))
                    {
                        // Keeping this port would make a later bind on port 0 fail, often the very next one: taking it as
                        // the even port after 65533 leaves the counter just before it.
                        logger.LogDebug("CreateBoundSocket closing socket on {LocalEndPoint}, the last port Windows assigns is left free, request new bind.", socket.LocalEndPoint);
                        success = false;
                    }
                    else
                    {
                        if (requireEvenPort && boundPort % 2 != 0)
                        {
                            logger.LogDebug("CreateBoundSocket even port required, closing socket on {LocalEndPoint} and retrying on {NextPort}.", socket.LocalEndPoint, boundPort + 1);

                            // Close the socket, create a new one and try binding on the next consecutive port.
                            socket.Close();
                            socket = CreateSocket(addressFamily, protocolType, useDualMode);
                            BindSocket(socket, bindAddress, boundPort + 1);
                        }
                        else
                        {
                            if (addressFamily == AddressFamily.InterNetworkV6)
                            {
                                logger.LogDebug("CreateBoundSocket successfully bound on {LocalEndPoint}, dual mode {DualMode}.", socket.LocalEndPoint, socket.DualMode);
                            }
                            else
                            {
                                logger.LogDebug("CreateBoundSocket successfully bound on {LocalEndPoint}.", socket.LocalEndPoint);
                            }
                        }

                        success = true;
                    }
                }
                catch (SocketException sockExcp)
                {
                    if (sockExcp.SocketErrorCode == SocketError.AddressAlreadyInUse)
                    {
                        // Try again if the port is already in use.
                        logger.Log(portInUseLevel, "Address already in use exception attempting to bind socket, attempt {BindAttempts}.", bindAttempts);
                        success = false;
                    }
                    else if (sockExcp.SocketErrorCode == SocketError.AccessDenied)
                    {
                        // This exception seems to be interchangeable with address already in use. Perhaps a race condition with another process
                        // attempting to bind at the same time.
                        logger.Log(portInUseLevel, "Access denied exception attempting to bind socket, attempt {BindAttempts}.", bindAttempts);
                        success = false;
                    }
                    else
                    {
                        logger.LogError(sockExcp, "SocketException in NetServices.CreateBoundSocket. {ErrorMessage}", sockExcp.Message);
                        throw;
                    }
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception in NetServices.CreateBoundSocket attempting the initial socket bind on address {BindAddress}.", bindAddress);
                    throw;
                }
                finally
                {
                    if (!success)
                    {
                        socket?.Close();
                    }
                }

                if (success || port != 0)
                {
                    // If the bind was requested on a specific port there is no need to try again.
                    break;
                }
                else
                {
                    bindAttempts++;
                }
            }

            if (success)
            {
                if (protocolType == ProtocolType.Udp)
                {
                    DisableUdpConnectionReset(socket);
                }

                return socket;
            }
            else
            {
                throw new ApplicationException($"Unable to bind socket using end point {logEp}.");
            }
        }

        /// <summary>
        /// Whether a port is the one that has to be left free on Windows, see <see cref="WINDOWS_LAST_ASSIGNED_PORT"/>.
        /// </summary>
        private static bool IsWindowsLastAssignedPort(int port) =>
            port == WINDOWS_LAST_ASSIGNED_PORT && RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        private static void BindSocket(Socket socket, IPAddress bindAddress, int port)
        {
            // Nasty code warning. On Windows Subsystem for Linux (WSL) on Windows 10
            // the OS lets a socket bind on an IPv6 dual mode port even if there
            // is an IPv4 socket bound to the same port. To prevent this occurring 
            // a test IPv4 socket bind is carried out.
            // This happen even if the exclusive address socket option is set.
            // See https://github.com/dotnet/runtime/issues/36618.
            if (port != 0 &&
                socket.AddressFamily == AddressFamily.InterNetworkV6 &&
                socket.DualMode && IPAddress.IPv6Any.Equals(bindAddress) &&
                Environment.OSVersion.Platform == PlatformID.Unix &&
                RuntimeInformation.OSDescription.Contains("Microsoft"))
            {
                // Create a dummy IPv4 socket and attempt to bind it to the same port
                // to check the port isn't already in use.
                if (Socket.OSSupportsIPv4)
                {
                    logger.LogDebug("WSL detected, carrying out bind check on 0.0.0.0:{Port}.", port);

                    using (Socket testSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                    {
                        testSocket.Bind(new IPEndPoint(IPAddress.Any, port));
                        testSocket.Close();
                    }
                }
            }

            socket.Bind(new IPEndPoint(bindAddress, port));
        }

        private static Socket CreateSocket(AddressFamily addressFamily, ProtocolType protocol, bool useDualMode = true)
        {
            var sock = new Socket(addressFamily, protocol == ProtocolType.Tcp ? SocketType.Stream : SocketType.Dgram, protocol);
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);

            if (addressFamily == AddressFamily.InterNetworkV6)
            {
                if (!useDualMode)
                {
                    sock.DualMode = false;
                }
                else
                {
                    sock.DualMode = SupportsDualModeIPv4PacketInfo;
                }
            }
            return sock;
        }

        /// <summary>
        /// Attempts to create and bind a new RTP UDP Socket, and optionally an control (RTCP), socket(s).
        /// The RTP and control sockets created are IPv4 and IPv6 dual mode sockets which means they can send and receive
        /// either IPv4 or IPv6 packets.
        /// </summary>
        /// <param name="createControlSocket">True if a control (RTCP) socket should be created. Set to false if RTP
        /// and RTCP are being multiplexed on the same connection.</param>
        /// <param name="bindAddress">Optional. If null The RTP and control sockets will be created as IPv4 and IPv6 dual mode 
        /// sockets which means they can send and receive either IPv4 or IPv6 packets. If the bind address is specified an attempt
        /// will be made to bind the RTP and optionally control listeners on it.</param>
        /// <param name="bindPort">Optional. If 0 the choice of port will be left up to the Operating System. If specified
        /// a single attempt will be made to bind on the port.</param>
        /// <param name="portRange">Optional. If non-null the choice of port will be left up to the PortRange. Multiple ports will be
        /// tried before giving up. The parameter bindPort is ignored.</param>
        /// <param name="rtpSocket">An output parameter that will contain the allocated RTP socket.</param>
        /// <param name="controlSocket">An output parameter that will contain the allocated control (RTCP) socket.</param>
        public static void CreateRtpSocket(
            bool createControlSocket,
            IPAddress bindAddress,
            int bindPort,
            PortRange portRange,
            out Socket rtpSocket,
            out Socket controlSocket)
        {
            CreateRtpSocket(createControlSocket, ProtocolType.Udp, bindAddress, bindPort, portRange, true, true, out rtpSocket, out controlSocket);
        }

        /// <summary>
        /// Attempts to create and bind a new RTP Socket with protocol, and optionally an control (RTCP), socket(s).
        /// The RTP and control sockets created are IPv4 and IPv6 dual mode sockets which means they can send and receive
        /// either IPv4 or IPv6 packets.
        /// </summary>
        /// <param name="createControlSocket">True if a control (RTCP) socket should be created. Set to false if RTP
        /// and RTCP are being multiplexed on the same connection.</param>
        /// <param name="protocolType">Procotol used by socket</param>
        /// <param name="bindAddress">Optional. If null The RTP and control sockets will be created as IPv4 and IPv6 dual mode 
        /// sockets which means they can send and receive either IPv4 or IPv6 packets. If the bind address is specified an attempt
        /// will be made to bind the RTP and optionally control listeners on it.</param>
        /// <param name="bindPort">Optional. If 0 the choice of port will be left up to the Operating System. If specified
        /// a single attempt will be made to bind on the port.</param>
        /// <param name="portRange">Optional. If non-null the choice of port will be left up to the PortRange. Multiple ports will be
        /// tried before giving up: all those in the range, unless that takes too long or the range was found full a moment ago.
        /// The parameter bindPort is ignored.</param>
        /// <param name="requireEvenPort"></param>
        /// <param name="useDualMode"></param>
        /// <param name="rtpSocket">An output parameter that will contain the allocated RTP socket.</param>
        /// <param name="controlSocket">An output parameter that will contain the allocated control (RTCP) socket.</param>
        public static void CreateRtpSocket(
            bool createControlSocket,
            ProtocolType protocolType,
            IPAddress bindAddress,
            int bindPort,
            PortRange portRange,
            bool requireEvenPort,
            bool useDualMode,
            out Socket rtpSocket,
            out Socket controlSocket)
        {
            if (bindAddress == null)
            {
                bindAddress = (Socket.OSSupportsIPv6 && SupportsDualModeIPv4PacketInfo) ? IPAddress.IPv6Any : IPAddress.Any;
            }

            CheckBindAddressAndThrow(bindAddress);

            IPEndPoint bindEP = new IPEndPoint(bindAddress, bindPort);
            logger.LogDebug("CreateRtpSocket attempting to create and bind RTP socket(s) on {bindEP}.", bindEP);

            rtpSocket = null;
            controlSocket = null;
            int bindAttempts = 0;
            int maxBindAttempts = MAXIMUM_UDP_PORT_BIND_ATTEMPTS + (portRange?.RtpPortCount ?? 0);
            LogLevel portInUseLevel = portRange == null ? LogLevel.Warning : LogLevel.Debug;
            Stopwatch walkTimer = null;
            bool isKnownFull = false;

            while (bindAttempts < maxBindAttempts)
            {
                if (bindAttempts >= MAXIMUM_UDP_PORT_BIND_ATTEMPTS)
                {
                    // The ports the range handed out are all in use. Go through it once, so that a call only fails if there
                    // really is no port left. A large range that is full takes long to go through, so there is a time limit
                    // and all the callers stop once one of them has found it full.
                    walkTimer ??= Stopwatch.StartNew();
                    isKnownFull = portRange.IsRecentlyExhausted;
                    if (isKnownFull || walkTimer.Elapsed >= MaxPortRangeWalk)
                    {
                        break;
                    }
                }

                // Windows hands out ephemeral ports from a sequential, system-wide counter, so the control port this
                // caller needs (RTP port + 1) is the next port the OS gives to anyone else binding on port 0. Without
                // this lock, callers creating RTP sockets at the same moment can keep taking each other's control
                // port, in lockstep, until one of them runs out of bind attempts.
                lock (_rtpSocketAllocationLock)
                {
                    try
                    {
                        if (portRange != null)
                        {
                            bindPort = walkTimer == null ? portRange.GetNextPort() : portRange.GetPortAfter(bindPort);

                            if (protocolType == ProtocolType.Udp && portRange.IsHeld(bindAddress, bindPort))
                            {
                                // One of this process's own channels has it.
                                bindAttempts++;
                                continue;
                            }
                        }
                        rtpSocket = CreateBoundSocket(bindPort, bindAddress, protocolType, requireEvenPort, useDualMode, portInUseLevel);
                        rtpSocket.ReceiveBufferSize = UDP_RECEIVE_BUFFER_SIZE;
                        rtpSocket.SendBufferSize = RTP_SEND_BUFFER_SIZE;

                        if (createControlSocket)
                        {
                            // For legacy VoIP the RTP and Control sockets need to be consecutive with the RTP port being
                            // an even number.
                            int rtpPort = (rtpSocket.LocalEndPoint as IPEndPoint).Port;
                            int controlPort = rtpPort + 1;

                            // Hopefully the next OS port allocation will be back in range.
                            if (controlPort <= IPEndPoint.MaxPort)
                            {
                                // This bind is being attempted on a specific port and can therefore legitimately fail if the port is already in use.
                                // Certain expected failure are caught and the attempt to bind two consecutive port will be re-attempted.
                                controlSocket = CreateBoundSocket(controlPort, bindAddress, protocolType, false, true, portInUseLevel);
                                controlSocket.ReceiveBufferSize = UDP_RECEIVE_BUFFER_SIZE;
                                controlSocket.SendBufferSize = RTP_SEND_BUFFER_SIZE;
                            }
                        }
                    }
                    catch (ApplicationException) { }
                }

                if ((rtpSocket != null && (!createControlSocket || controlSocket != null)) || (bindPort != 0 && portRange == null))
                {
                    // If a specific bind port was specified only a single attempt to create the socket is made.
                    break;
                }
                else
                {
                    rtpSocket?.Close();
                    controlSocket?.Close();
                    bindAttempts++;

                    rtpSocket = null;
                    controlSocket = null;

                    if (portRange != null)
                    {
                        // Expected while other calls are using ports of the range.
                        logger.LogDebug("CreateRtpSocket port {BindPort} of the range is in use, bind attempt {BindAttempts}.", bindPort, bindAttempts);
                        continue;
                    }

                    logger.LogWarning("CreateRtpSocket failed to create and bind RTP socket(s) on {bindEP}, bind attempt {bindAttempts}.", bindEP, bindAttempts);

                    if (bindAttempts < maxBindAttempts)
                    {
                        // The lock doesn't cover another process allocating RTP ports at the same moment. It draws from
                        // the same counter and, retrying at the same pace, can keep taking this caller's control port.
                        // A short random pause, spanning several Windows timer ticks, knocks the two out of step.
                        Thread.Sleep(Crypto.GetRandomInt(1, MAXIMUM_RTP_BIND_RETRY_BACKOFF_MILLISECONDS));
                    }
                }
            }

            if (createControlSocket && rtpSocket != null && controlSocket != null)
            {
                if (rtpSocket.LocalEndPoint.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    logger.LogDebug("Successfully bound RTP socket {LocalEndPoint} (dual mode {DualMode}) and control socket {ControlEndPoint} (dual mode {ControlDualMode}).",
                        rtpSocket.LocalEndPoint, rtpSocket.DualMode, controlSocket.LocalEndPoint, controlSocket.DualMode);
                }
                else
                {
                    logger.LogDebug("Successfully bound RTP socket {LocalEndPoint} and control socket {ControlEndPoint}.",
                        rtpSocket.LocalEndPoint, controlSocket.LocalEndPoint);
                }
            }
            else if (!createControlSocket && rtpSocket != null)
            {
                if (rtpSocket.LocalEndPoint.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    logger.LogDebug("Successfully bound RTP socket {LocalEndPoint} (dual mode {DualMode}).", rtpSocket.LocalEndPoint, rtpSocket.DualMode);
                }
                else
                {
                    logger.LogDebug("Successfully bound RTP socket {LocalEndPoint}.", rtpSocket.LocalEndPoint);
                }
            }
            else
            {
                // Not if another caller has just reported it, or a steady flow of calls would keep the range marked as full.
                if (portRange != null && !isKnownFull)
                {
                    portRange.MarkExhausted();
                    logger.LogWarning("No free RTP port in range [{StartPort},{EndPort}] on {BindAddress}, {PortsTried} of {PortCount} tried.",
                        portRange.StartPort, portRange.EndPort, bindAddress, bindAttempts - MAXIMUM_UDP_PORT_BIND_ATTEMPTS, portRange.RtpPortCount);
                }

                throw new ApplicationException($"Failed to create and bind RTP socket using bind address {bindAddress}:{bindPort}(portRange=[{portRange?.StartPort},{portRange?.EndPort}],useDualMode={useDualMode},requireEvenPort={requireEvenPort},createControlSocket={createControlSocket},protocolType={protocolType}).");
            }
        }

        /// <summary>
        /// Dual mode sockets are created by default if an IPv6 bind address was specified.
        /// Dual mode needs to be disabled for Mac OS sockets as they don't support the use
        /// of dual mode and the receive methods that return packet information. Packet info
        /// is needed to get the remote recipient.
        /// </summary>
        /// <returns>True if the underlying OS supports dual mode IPv6 sockets WITH the socket ReceiveFrom methods
        /// which are required to get the remote end point. False if not</returns>
        private static bool DoCheckSupportsDualModeIPv4PacketInfo()
        {
            bool hasDualModeReceiveSupport = true;

            if (!Socket.OSSupportsIPv6)
            {
                hasDualModeReceiveSupport = false;
            }
            else
            {
                var testSocket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                testSocket.DualMode = true;

                try
                {
                    testSocket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
                    testSocket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReceiveTimeout, 1);
                    byte[] buf = new byte[1];
                    EndPoint remoteEP = new IPEndPoint(IPAddress.IPv6Any, 0);

                    testSocket.BeginReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remoteEP, (ar) => { try { testSocket.EndReceiveFrom(ar, ref remoteEP); } catch { } }, null);
                    hasDualModeReceiveSupport = true;
                }
                catch (PlatformNotSupportedException platExcp)
                {
                    logger.LogWarning(platExcp, "A socket 'receive from' attempt on a dual mode socket failed (dual mode RTP sockets will not be used) with a platform exception {Message}", platExcp.Message);
                    hasDualModeReceiveSupport = false;
                }
                catch (Exception excp)
                {
                    logger.LogWarning(excp, "A socket 'receive from' attempt on a dual mode socket failed (dual mode RTP sockets will not be used) with {Message}", excp.Message);
                    hasDualModeReceiveSupport = false;
                }
                finally
                {
                    testSocket.Close();
                }
            }

            return hasDualModeReceiveSupport;
        }

        /// <summary>
        /// This method utilises the OS routing table to determine the local IP address to connect to a destination end point.
        /// It selects the correct local IP address, on a potentially multi-honed host, to communicate with a destination IP address.
        /// See https://github.com/sipsorcery/sipsorcery/issues/97 for elaboration.
        /// </summary>
        /// <param name="destination">The remote destination to find a local IP address for.</param>
        /// <returns>The local IP address to use to connect to the remote end point.</returns>
        public static IPAddress GetLocalAddressForRemote(IPAddress destination)
        {
            if (destination == null || IPAddress.Any.Equals(destination) || IPAddress.IPv6Any.Equals(destination))
            {
                return null;
            }

            // On an IPv6-only network an IPv4 destination is reached through the NAT64 gateway, from a
            // local IPv6 address. The cache is by the address sent to, so it follows the translator.
            destination = Nat64.ToNetwork(destination);

            if (m_localAddressTable.TryGetValue(destination, out var cachedAddress))
            {
                if (DateTime.Now.Subtract(cachedAddress.Item2).TotalSeconds < LOCAL_ADDRESS_CACHE_LIFETIME_SECONDS)
                {
                    // Cached item is valid, return the value
                    return cachedAddress.Item1;
                }
                else
                {
                    m_localAddressTable.TryRemove(destination, out _);
                }
            }

            IPAddress localAddress = null;

            if (destination.AddressFamily == AddressFamily.InterNetwork || destination.IsIPv4MappedToIPv6)
            {
                using (UdpClient udpClient = new UdpClient())
                {
                    try
                    {
                        udpClient.Connect(destination.MapToIPv4(), NETWORK_TEST_PORT);
                        localAddress = (udpClient.Client.LocalEndPoint as IPEndPoint)?.Address;
                    }
                    catch (SocketException)
                    {
                        // Socket exception is thrown if the OS cannot find a suitable entry in the routing table.
                    }
                }
            }
            else
            {
                using (UdpClient udpClient = new UdpClient(AddressFamily.InterNetworkV6))
                {
                    try
                    {
                        udpClient.Connect(destination, NETWORK_TEST_PORT);
                        localAddress = (udpClient.Client.LocalEndPoint as IPEndPoint)?.Address;
                    }
                    catch (SocketException)
                    {
                        // Socket exception is thrown if the OS cannot find a suitable entry in the routing table.
                    }
                }

            }

            if (localAddress != null)
            {
                m_localAddressTable.TryAdd(destination, new Tuple<IPAddress, DateTime>(localAddress, DateTime.Now));
            }

            return localAddress;
        }

        /// <summary>
        /// Gets the default local address for this machine for communicating with the Internet.
        /// </summary>
        /// <returns>The local address this machine should use for communicating with the Internet.</returns>
        public static IPAddress GetLocalAddressForInternet()
        {
            var internetAddress = IPAddress.Parse(INTERNET_IPADDRESS);
            return GetLocalAddressForRemote(internetAddress);
        }

        /// <summary>
        /// Gets the default local IPv6 address for this machine for communicating with the Internet.
        /// </summary>
        /// <returns>The local address this machine should use for communicating with the Internet.</returns>
        public static IPAddress GetLocalIPv6AddressForInternet()
        {
            var internetAddress = IPAddress.Parse(INTERNET_IPv6ADDRESS);
            return GetLocalAddressForRemote(internetAddress);
        }

        /// <summary>
        /// Determines the local IP address to use to connection a remote address and
        /// returns all the local addresses (IPv4 and IPv6) that are bound to the same 
        /// interface. The main (and probably sole) use case for this method is 
        /// gathering host candidates for a WebRTC ICE session. Rather than selecting
        /// ALL local IP addresses only those on the interface needed to connect to
        /// the destination are returned.
        /// </summary>
        /// <param name="destination">Optional. If not specified the interface that
        /// connects to the Internet will be used.</param>
        /// <param name="includeAllInterfaces">By default only the single interface that is used to
        /// connect to the destination address (or internet address if it's null) will be 
        /// used to get the list of IP addresses. This default behaviour is to shield all local
        /// IP addresses being included in ICE candidates. In some circumstances, and after
        /// weighing up the security concerns, it's very useful to include all interfaces in
        /// when generating the address list. Setting this parameter to true will cause all 
        /// interfaces to be used irrespective of the destination address.</param>
        /// <returns>A list of local IP addresses on the identified interface(s).</returns>
        public static List<IPAddress> GetLocalAddressesOnInterface(IPAddress destination, bool includeAllInterfaces = false)
        {
#if ANDROID
            var ipAddresses = GetLocalAddressAndroid();
            if (includeAllInterfaces)
            {
                return ipAddresses;
            }

            return new List<IPAddress>() { GetLocalAddressForRemote(destination ?? IPAddress.Parse(INTERNET_IPADDRESS)) };
#else
            IPAddress localAddress = GetLocalAddressForRemote(destination ?? IPAddress.Parse(INTERNET_IPADDRESS));
            List<IPAddress> localAddresses = new List<IPAddress>();

            NetworkInterface[] adapters = NetworkInterface.GetAllNetworkInterfaces();
            foreach (NetworkInterface n in adapters)
            {
                // AC 5 Jun 2020: Network interface status is reported as Unknown on WSL.
                if (n.OperationalStatus == OperationalStatus.Up || n.OperationalStatus == OperationalStatus.Unknown)
                {
                    IPInterfaceProperties ipProps = n.GetIPProperties();

                    if (includeAllInterfaces)
                    {
                        localAddresses.AddRange(ipProps.UnicastAddresses.Select(x => x.Address));
                    }
                    else if (localAddress == null || ipProps.UnicastAddresses.Any(x => x.Address.Equals(localAddress)))
                    {
                        // Use this interface if it has the local IP address for the destination.
                        // If the local address couldn't be determined use the first available interface.
                        localAddresses.AddRange(ipProps.UnicastAddresses.Select(x => x.Address));
                        break;
                    }
                }
            }
            return localAddresses;
#endif
        }

        /// <summary>
        /// Gets all the IP addresses for all active interfaces on the machine.
        /// </summary>
        /// <returns>A list of all local IP addresses.</returns>
        private static List<IPAddress> GetAllLocalIPAddresses()
        {
#if ANDROID
            return GetLocalAddressAndroid(); 
#else
            List<IPAddress> localAddresses = new List<IPAddress>();

            NetworkInterface[] adapters = NetworkInterface.GetAllNetworkInterfaces();
            foreach (NetworkInterface n in adapters)
            {
                // AC 5 Jun 2020: Network interface status is reported as Unknown on WSL.
                if (n.OperationalStatus == OperationalStatus.Up || n.OperationalStatus == OperationalStatus.Unknown)
                {
                    IPInterfaceProperties ipProps = n.GetIPProperties();
                    foreach (var unicastAddr in ipProps.UnicastAddresses)
                    {
                        localAddresses.Add(unicastAddr.Address);
                    }
                }
            }

            return localAddresses;
#endif
        }

#if ANDROID
        public static List<IPAddress> GetLocalAddressAndroid()
        {
            var inetEnum = Java.Net.NetworkInterface.NetworkInterfaces;
            if (inetEnum is null)
            {
                return new List<IPAddress>();
            }

            var ipAddresses = new List<IPAddress>();
            foreach (var interfaces in Java.Util.Collections.List(inetEnum))
            {
                var addresses = (interfaces as Java.Net.NetworkInterface)?.InetAddresses;
                if (addresses == null)
                {
                    continue;
                }

                foreach (Java.Net.InetAddress address in Java.Util.Collections.List(addresses))
                {
                    if (address.HostAddress == null || address.IsLoopbackAddress || !(address is Java.Net.Inet4Address))
                    {
                        continue;
                    }
                    ipAddresses.Add(IPAddress.Parse(address.HostAddress));
                }
            }

            return ipAddresses;
        }
#endif

        /// <summary>
        /// Check if the OS has an active IPv6 address configured.
        /// </summary>
        public static bool HasActiveIPv6Address()
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up)
                .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                .Any(addr => addr.Address.AddressFamily == AddressFamily.InterNetworkV6);
        }
    }
}
