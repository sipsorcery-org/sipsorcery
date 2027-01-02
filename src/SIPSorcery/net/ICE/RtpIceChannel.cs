//-----------------------------------------------------------------------------
// Filename: RtpIceChannel.cs
//
// Description: Represents an RTP channel with ICE connectivity checks as 
// described in the Interactive Connectivity Establishment RFC8445
// https://tools.ietf.org/html/rfc8445.
//
// Remarks:
//
// Support for the following standards or proposed standards 
// is included:
//
// - "Trickle ICE" as per draft RFC
//   https://tools.ietf.org/html/draft-ietf-ice-trickle-21.
//
// - "WebRTC IP Address Handling Requirements" as per draft RFC 
//   https://tools.ietf.org/html/draft-ietf-rtcweb-ip-handling-12
//   SECURITY NOTE: See https://tools.ietf.org/html/draft-ietf-rtcweb-ip-handling-12#section-5.2
//   for recommendations on how a WebRTC application should expose a
//   hosts IP address information. This implementation is using Mode 2.
//
// - Session Traversal Utilities for NAT (STUN)
//   https://tools.ietf.org/html/rfc8553
//
// - Traversal Using Relays around NAT (TURN): Relay Extensions to 
//   Session Traversal Utilities for NAT (STUN)
//   https://tools.ietf.org/html/rfc5766
//
// - Using Multicast DNS to protect privacy when exposing ICE candidates
//   draft-ietf-rtcweb-mdns-ice-candidates-04 [ed. not implemented as of 26 Jul 2020].
//   https://tools.ietf.org/html/draft-ietf-rtcweb-mdns-ice-candidates-04
//
// - Multicast DNS
//   https://tools.ietf.org/html/rfc6762
//
// Notes:
// The source from Chromium that performs the equivalent of this class
// (and much more) is:
// https://chromium.googlesource.com/external/webrtc/+/refs/heads/master/p2p/base/p2p_transport_channel.cc
//
// Multicast DNS: Chromium (and possibly other WebRTC stacks) make use of *.local
// DNS hostnames (see Multicast RFC linked above). Support for such hostnames is 
// not supported directly in this library because there is no underlying support
// in .NET Core. A callback hook is available so that an application can connect
// up an MDNS resolver if required.
// Windows 10 has recently introduced a level of support for MDNS:
// https://docs.microsoft.com/en-us/uwp/api/windows.networking.servicediscovery.dnssd?view=winrt-19041
// From a command prompt: 
// c:\> dns-md -B
// c:\> dns-sd -G v4 fbba6380-2cc4-41b1-ab0d-61548dd28a29.local
// c:\> dns-sd -G v6 b1f949b8-5ec9-41a6-b3ef-eb529f217de9.local
// But it's expected that it's highly unlikely support will be added to .NET Core
// any time soon (AC 26 Jul 2020).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 15 Mar 2020	Aaron Clauson	Created, Dublin, Ireland.
// 23 Jun 2020  Aaron Clauson   Renamed from IceSession to RtpIceChannel.
// 03 Oct 2022  Rafal Soares	Add support to TCP IceServer
// 13 Dec 2026  Claude Code - Opus 5.5	A timer callback stops only its own timer, never an ICE restart's.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

[assembly: InternalsVisibleToAttribute("SIPSorcery.UnitTests")]

namespace SIPSorcery.Net
{
    /// <summary>
    /// An RTP ICE Channel carries out connectivity checks with a remote peer in an
    /// attempt to determine the best destination end point to communicate with the
    /// remote party.
    /// </summary>
    /// <remarks>
    /// Local server reflexive candidates don't get added to the checklist since they are just local
    /// "host" candidates with an extra NAT address mapping. The NAT address mapping is needed for the
    /// remote ICE peer but locally a server reflexive candidate is always going to be represented by
    /// a "host" candidate.
    /// 
    /// Limitations:
    ///  - To reduce complexity only a single checklist is used. This is based on the main 
    ///    webrtc use case where RTP (audio and video) and RTCP are all multiplexed on a 
    ///    single socket pair. Therefore  there only needs to be a single component and single 
    ///    data stream. If an additional use case occurs then multiple checklists could be added.
    ///    
    /// Developer Notes:
    /// There are 4 main tasks occurring during the ICE checks:
    /// - Local candidates: ICE server checks (which can take seconds) are being carried out to
    ///   gather "server reflexive" and "relay" candidates.
    /// - Remote candidates: the remote peer should be trickling in its candidates which need to
    ///   be validated and if accepted new entries added to the checklist.
    /// - Checklist connectivity checks: the candidate pairs in the checklist need to have
    ///   connectivity checks sent.
    /// - Match STUN messages: STUN requests and responses are being received and need to be 
    ///   matched to either an ICE server check or a checklist entry check. After matching 
    ///   action needs to be taken to update the status of the ICE server or checklist entry
    ///   check.
    /// </remarks>
    public class RtpIceChannel : RTPChannel, ITurnAllocationHost, IIceChecksHost
    {
        /// <summary>
        /// The letters of a local username fragment and password. Each letter carries log2(26), about 4.7, bits, so
        /// 6 give 28 and 28 give 131: RFC 8445 section 5.3 asks for at least 24 bits for the username fragment and
        /// 128 for the password.
        /// </summary>
        private const int ICE_UFRAG_LENGTH = 6;
        private const int ICE_PASSWORD_LENGTH = 28;
        public const string SDP_MID = "0";
        public const int SDP_MLINE_INDEX = 0;

        /// <summary>
        /// The name servers that resolve remote candidates' host names, other than mDNS ones, or null for the
        /// system's. A channel uses the ones set when it's made.
        /// </summary>
        public static List<DnsClient.NameServer> DefaultNameServers { get; set; }

        /// <summary>
        /// ICE transaction spacing interval in milliseconds.
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc8445#section-14.
        /// </remarks>
        internal const int Ta = 50;

        private static readonly ILogger logger = LogFactory.CreateLogger<RtpIceChannel>();

        /// <summary>
        /// The period in seconds after which a connection will be flagged as disconnected, if nothing has come
        /// from the remote peer and two checks in a row have gone unanswered. Checks are 4 to 6 s apart.
        /// </summary>
        public static int DISCONNECTED_TIMEOUT_PERIOD = 8;

        /// <summary>
        /// The period in seconds after which a connection will be flagged as failed: one being made, or one
        /// that was connected, if nothing has come from the remote peer and four checks in a row have gone
        /// unanswered.
        /// </summary>
        public static int FAILED_TIMEOUT_PERIOD = 16;

        /// <summary>
        /// How long, in milliseconds, the controlling agent holds off nominating a relayed pair whose check
        /// has succeeded while a relayed pair of higher priority is still being checked: a relay reached
        /// over UDP outranks one reached over TCP, and both are gathered, so when both work the UDP one is
        /// nominated even if the TCP one answered first. A working relay answers well within it; one that
        /// doesn't answer by then isn't waited for.
        /// </summary>
        public static int RELAYED_NOMINATION_WAIT_MS = 1000;

        /// <summary>
        /// The period in seconds after which a CreatePermission will be sent.
        /// </summary>
        public static int REFRESH_PERMISSION_PERIOD = 240;

        /// <summary>
        /// The lifetime value used in refresh request.
        /// </summary>
        public static uint ALLOCATION_TIME_TO_EXPIRY_VALUE = 600;

        /// <summary>
        /// The longest, in milliseconds, RTP relayed through a TURN server reached over TCP or TLS can wait
        /// to be sent. TCP turns a stall on the path into delay: media that can't be sent waits, then
        /// arrives in a burst, too late to be played. RTP that waits longer than this is dropped instead,
        /// as it would be over UDP, and counted in <see cref="TurnTcpMediaPacketsDropped"/>. STUN, TURN
        /// requests, DTLS and RTCP are never dropped. Applies to connections made after it's set.
        /// </summary>
        public static int TURN_TCP_MAX_MEDIA_DELAY = 100;

        /// <summary>
        /// The most unsent data, in bytes, the operating system holds for a TURN server reached over TCP
        /// or TLS, where it can be told (TCP_NOTSENT_LOWAT, on Linux, Android and Apple's platforms). Data
        /// the system holds can't be dropped, so it's kept small and the rest waits where it can be, for
        /// at most <see cref="TURN_TCP_MAX_MEDIA_DELAY"/>. Applies to channels created after it's set.
        /// </summary>
        public static int TURN_TCP_NOTSENT_LOWAT = 1024;

        /// <summary>
        /// The send buffer size, in bytes, for a TURN server reached over TCP or TLS where the operating
        /// system can't limit only the unsent data (Windows, and .NET Framework and .NET Standard builds).
        /// The buffer holds data sent but not yet acknowledged too, so it also caps the connection's
        /// rate, at about this much per round trip. Applies to channels created after it's set.
        /// </summary>
        public static int TURN_TCP_SEND_BUFFER_SIZE = 8192;

        /// <summary>
        /// Gathers the local candidates, from the STUN and TURN servers too.
        /// </summary>
        internal readonly IceGatherer _gatherer;

        /// <summary>
        /// The channel's clock, UTC. Every elapsed time in the channel, its ICE servers and its candidate
        /// pairs is measured with it.
        /// </summary>
        private Func<DateTime> _clock = () => DateTime.UtcNow;

        /// <summary>
        /// Reads <see cref="_clock"/> when called, for the ICE servers and candidate pairs, so that they
        /// follow a clock set after they're made.
        /// </summary>
        private readonly Func<DateTime> _readClock;

        /// <summary>
        /// The TCP and TLS connections to the STUN and TURN servers reached that way.
        /// </summary>
        internal readonly IceServerConnections _iceServerConnections;

        /// <summary>
        /// The TURN allocation each channel number was taken by. A number is used once on this channel, so
        /// that data in ChannelData is known to be from the peer it was bound to, and by which server.
        /// </summary>
        private readonly ConcurrentDictionary<ushort, TurnClientAllocation> _turnChannels = new ConcurrentDictionary<ushort, TurnClientAllocation>();

        private int _lastChannelNumber = TurnChannelData.MIN_CHANNEL_NUMBER - 1;

        public RTCIceComponent Component { get; private set; }

        public RTCIceGatheringState IceGatheringState => _gatherer.State;

        public RTCIceConnectionState IceConnectionState => _checks.State;

        /// <summary>
        /// True if we are the "controlling" ICE agent (we initiated the communications) or
        /// false if we are the "controlled" agent.
        /// </summary>
        public bool IsController
        {
            get => _checklist.IsController;
            internal set => _checklist.IsController = value;
        }

        /// <summary>
        /// Optional hook to normalize the source endpoint of received STUN binding requests
        /// before they're matched against the remote candidate list / checklist. Used to
        /// reconcile hairpin scenarios where a peer reaches this agent via a TURN relay
        /// running on the same machine — the observed source IP is a local interface address
        /// but the remote candidate was advertised with the relay's public IP. The delegate
        /// returns the translated endpoint, or <c>null</c> / the input unchanged when no
        /// translation applies. <see cref="RTCPeerConnection.RemoteEndpointTranslator"/>
        /// forwards its value here.
        /// </summary>
        public Func<IPEndPoint, IPEndPoint> RemoteEndpointTranslator { get; set; }

        /// <summary>
        /// The list of host ICE candidates that have been gathered for this peer.
        /// </summary>
        public List<RTCIceCandidate> Candidates
        {
            get
            {
                return _gatherer.Candidates;
            }
        }

        /// <summary>
        /// The remote candidates and credentials, for the current ICE generation and those before a restart.
        /// </summary>
        internal readonly IceRemoteCandidates _remoteCandidates;

        /// <summary>
        /// The candidate pairs, the one in use, and the ICE role.
        /// </summary>
        internal readonly IceChecklist _checklist;

        /// <summary>
        /// The connectivity checks on the pairs, and the connection state.
        /// </summary>
        internal readonly IceConnectivityChecks _checks;

        /// <summary>
        /// Whether the OS routing table has a route to an IPv6 remote candidate's address. A host with
        /// IPv6 enabled but no IPv6 Internet access (for example only unique local addresses) would otherwise
        /// pair every remote IPv6 candidate and every check sent on those pairs would fail with a network
        /// unreachable error. Settable for unit tests.
        /// </summary>
        internal Func<IPAddress, bool> HasRouteToIPv6 = destination => NetServices.GetLocalAddressForRemote(destination) != null;

        /// <summary>
        /// If the connectivity checks are successful this will hold the entry that was 
        /// nominated by the connection check process.
        /// </summary>
        public ChecklistEntry NominatedEntry => _checklist.NominatedEntry;

        /// <summary>
        /// A copy of the ICE checklist as it is now: each candidate pair, its state, and the checks
        /// each way on it. For diagnostics, such as saying which of the remote peer's candidates
        /// answered and which never did when ICE fails. The pairs are copied under the checklist's
        /// lock, so the list does not change as it is read; it is empty once the channel is closed.
        /// </summary>
        /// <returns>The candidate pairs, in the checklist's priority order.</returns>
        public IReadOnlyList<IceCandidatePairStats> GetChecklistSnapshot() => _checklist.GetSnapshot();

        /// <summary>
        /// The RTP packets relayed through a TURN server reached over TCP or TLS that were dropped because
        /// the connection couldn't send them within <see cref="TURN_TCP_MAX_MEDIA_DELAY"/>. A count that
        /// keeps rising means the path to the TURN server can't carry the media at the rate it's sent.
        /// </summary>
        public long TurnTcpMediaPacketsDropped => _iceServerConnections.MediaPacketsDropped;

        /// <summary>
        /// The bytes of the RTP packets counted in <see cref="TurnTcpMediaPacketsDropped"/>, as framed for
        /// the TURN server.
        /// </summary>
        public long TurnTcpMediaBytesDropped => _iceServerConnections.MediaBytesDropped;

        /// <summary>
        /// The TURN channel relayed data to the nominated peer goes in, or null while it goes in Send
        /// indications: before the channel is bound, or if it couldn't be.
        /// </summary>
        internal ushort? MediaChannelNumber => (NominatedEntry?.Relay as TurnClientAllocation)?.MediaChannelNumber;

        /// <summary>
        /// The clock the channel measures time with, UTC: <see cref="DateTime.UtcNow"/> unless a test sets
        /// another, to move time on without waiting, as to when a TURN allocation, permission or channel is
        /// due to be refreshed. Its ICE servers and candidate pairs read it too.
        /// </summary>
        internal Func<DateTime> Clock
        {
            get => _clock;
            set => _clock = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// The local ICE username fragment. An ICE restart replaces it (RFC 8445 Section 9).
        /// </summary>
        public string LocalIceUser => _checks.LocalUsernameFragment;

        /// <summary>
        /// The local ICE password. An ICE restart replaces it (RFC 8445 Section 9).
        /// </summary>
        public string LocalIcePassword => _checks.LocalPassword;

        public string RemoteIceUser => _remoteCandidates.UsernameFragment;
        public string RemoteIcePassword => _remoteCandidates.Password;

        private bool _closed = false;

        // Each timer's callback is given the timer it belongs to (see StartTimer). An ICE restart replaces the
        // timers while a callback of one from before it may still be running, on a thread pool thread, and that
        // callback stops only its own timer, so the restart's go on.
        internal Timer _connectivityChecksTimer;
        internal Timer _processIceServersTimer;
        private Timer _refreshTurnTimer;

        /// <summary>
        /// Held to start, replace and stop the timers, so that a timer callback deciding whether its own timer is
        /// still the channel's isn't overtaken by an ICE restart or <see cref="Close"/> doing it.
        /// </summary>
        private readonly object _timersLock = new object();

        public event Action<RTCIceCandidate> OnIceCandidate;
        public event Action<RTCIceConnectionState> OnIceConnectionStateChange;
        public event Action<RTCIceGatheringState> OnIceGatheringStateChange;
        public event Action<RTCIceCandidate, string> OnIceCandidateError;

        /// <summary>
        /// This event gets fired when a STUN message is sent by this channel.
        /// The event is for diagnostic purposes only.
        /// Parameters:
        ///  - STUNMessage: The STUN message that was sent.
        ///  - IPEndPoint: The remote end point the STUN message was sent to.
        ///  - bool: True if the message was sent via a TURN server relay.
        /// </summary>
        public event Action<STUNMessage, IPEndPoint, bool> OnStunMessageSent;

        /// <summary>
        /// An optional callback function to resolve remote ICE candidates with MDNS hostnames.
        /// </summary>
        /// <remarks>
        /// The order is <see cref="MdnsGetAddresses"/>, then <see cref="MdnsResolve"/>.
        /// If both are null system <see cref="Dns">DNS resolver</see> will be used.
        /// </remarks>
        public Func<string, Task<IPAddress>> MdnsResolve;

        /// <summary>
        /// An optional callback function to resolve remote ICE candidates with MDNS hostnames.
        /// </summary>
        /// <remarks>
        /// The order is <see cref="MdnsGetAddresses"/>, then <see cref="MdnsResolve"/>.
        /// If both are null system <see cref="Dns">DNS resolver</see> will be used.
        /// </remarks>
        public Func<string, Task<IPAddress[]>> MdnsGetAddresses;

        /// <summary>
        /// The socket for each STUN or TURN server reached over TCP or TLS, by the server's URI. A server's is
        /// replaced when it's connected to again, as after a failed attempt or by an ICE restart, and the last
        /// one is closed.
        /// </summary>
        public Dictionary<STUNUri, Socket> RtpTcpSocketByUri => _iceServerConnections.Sockets;

        /// <summary>
        /// The receiver for each STUN or TURN server reached over TCP, by the server's URI, once gathering
        /// has started. A server's is replaced along with its socket, see <see cref="RtpTcpSocketByUri"/>. A
        /// server reached over TLS has none, its stream having a read loop instead. It's the
        /// dictionary the channel's connections use, for subclasses.
        /// </summary>
        protected Dictionary<STUNUri, IceTcpReceiver> m_rtpTcpReceiverByUri;

        /// <summary>
        /// Creates a new instance of an RTP ICE channel to provide RTP channel functions 
        /// with ICE connectivity checks.
        /// </summary>
        public RtpIceChannel() :
            this(null, RTCIceComponent.rtp)
        { }

        /// <summary>
        /// Creates a new instance of an RTP ICE channel to provide RTP channel functions 
        /// with ICE connectivity checks.
        /// </summary>
        /// <param name="bindAddress"> Optional. If this is not set then the default is to 
        /// bind to the IPv6 wildcard address in dual mode to the IPv4 wildcard address if
        /// IPv6 is not available.</param>
        /// <param name="component">The component (RTP or RTCP) the channel is being used for. Note
        /// for cases where RTP and RTCP are multiplexed the component is set to RTP.</param>
        /// <param name="iceServers">A list of STUN or TURN servers that can be used by this ICE agent.</param>
        /// <param name="policy">Determines which ICE candidates can be used in this RTP ICE Channel.</param>
        /// <param name="includeAllInterfaceAddresses">If set to true then IP addresses from ALL local  
        /// interfaces will be used for host ICE candidates. If left as the default false value host 
        /// candidates will be restricted to the single interface that the OS routing table matches to
        /// the destination address or the Internet facing interface if the destination is not known.
        /// The restrictive behaviour is as per the recommendation at:
        /// https://tools.ietf.org/html/draft-ietf-rtcweb-ip-handling-12#section-5.2.
        /// </param>
        public RtpIceChannel(
            IPAddress bindAddress,
            RTCIceComponent component,
            List<RTCIceServer> iceServers = null,
            RTCIceTransportPolicy policy = RTCIceTransportPolicy.all,
            bool includeAllInterfaceAddresses = false,
            int bindPort = 0,
            PortRange rtpPortRange = null) :
            this(bindAddress, component, iceServers, policy, includeAllInterfaceAddresses, bindPort, rtpPortRange, null)
        { }

        /// <summary>
        /// Creates a new instance of an RTP ICE channel to provide RTP channel functions
        /// with ICE connectivity checks, with the application's own check of the certificate
        /// of a STUN or TURN server reached over TLS.
        /// </summary>
        /// <param name="bindAddress"> Optional. If this is not set then the default is to
        /// bind to the IPv6 wildcard address in dual mode to the IPv4 wildcard address if
        /// IPv6 is not available.</param>
        /// <param name="component">The component (RTP or RTCP) the channel is being used for. Note
        /// for cases where RTP and RTCP are multiplexed the component is set to RTP.</param>
        /// <param name="iceServers">A list of STUN or TURN servers that can be used by this ICE agent.</param>
        /// <param name="policy">Determines which ICE candidates can be used in this RTP ICE Channel.</param>
        /// <param name="includeAllInterfaceAddresses">If set to true then IP addresses from ALL local
        /// interfaces will be used for host ICE candidates. If false host candidates are restricted to
        /// the single interface that the OS routing table matches to the destination address or the
        /// Internet facing interface if the destination is not known.</param>
        /// <param name="bindPort">The port to bind to, or 0 for any.</param>
        /// <param name="rtpPortRange">Optional. The range of ports to bind to.</param>
        /// <param name="iceServerCertificateValidation">Checks the certificate of a STUN or TURN server
        /// reached over TLS, a stuns: or turns: URL. Null for the default check, which accepts a
        /// certificate only if it is valid for the host name in the URL and chains to a root this
        /// machine trusts. Give one to accept a test server's self signed certificate, or to pin the
        /// certificate a server is expected to present.</param>
        public RtpIceChannel(
            IPAddress bindAddress,
            RTCIceComponent component,
            List<RTCIceServer> iceServers,
            RTCIceTransportPolicy policy,
            bool includeAllInterfaceAddresses,
            int bindPort,
            PortRange rtpPortRange,
            RemoteCertificateValidationCallback iceServerCertificateValidation) :
            base(false, bindAddress, bindPort, rtpPortRange)
        {
            Component = component;
            iceServers = iceServers != null ? new List<RTCIceServer>(iceServers) : null;
            _readClock = () => _clock();

            string localIceUser = Crypto.GetRandomString(ICE_UFRAG_LENGTH);

            var localCandidate = new RTCIceCandidate(new RTCIceCandidateInit
            {
                sdpMid = SDP_MID,
                sdpMLineIndex = SDP_MLINE_INDEX,
                usernameFragment = localIceUser
            });

            localCandidate.SetAddressProperties(
                RTCIceProtocol.udp,
                base.RTPLocalEndPoint.Address,
                (ushort)base.RTPLocalEndPoint.Port,
                RTCIceCandidateType.host,
                null,
                0);

            _iceServerConnections = new IceServerConnections(
                iceServers,
                bindAddress,
                bindPort,
                rtpPortRange,
                iceServerCertificateValidation,
                OnRTPPacketReceived,
                () => IsClosed,
                _readClock);
            m_rtpTcpReceiverByUri = _iceServerConnections.Receivers;

            if (_iceServerConnections.Sockets.Count > 0)
            {
                // From here on, not from when gathering starts: a channel can be closed before that.
                OnClosed += CloseTcp;
            }

            _gatherer = new IceGatherer(
                iceServers,
                policy,
                bindAddress,
                includeAllInterfaceAddresses,
                _iceServerConnections,
                this,
                PairRelayCandidate,
                _readClock)
            {
                UsernameFragment = localIceUser
            };
            _gatherer.OnCandidate += candidate => OnIceCandidate?.Invoke(candidate);
            _gatherer.OnStateChange += state => OnIceGatheringStateChange?.Invoke(state);

            _remoteCandidates = new IceRemoteCandidates(component, DefaultNameServers);
            _remoteCandidates.OnCandidateError += (candidate, error) => OnIceCandidateError?.Invoke(candidate, error);

            _checklist = new IceChecklist(localCandidate, _remoteCandidates, CanReach, GetMdnsResolver, _readClock);

            _checks = new IceConnectivityChecks(_checklist, _remoteCandidates, _gatherer, policy, this, _readClock)
            {
                LocalUsernameFragment = localIceUser,
                LocalPassword = Crypto.GetRandomString(ICE_PASSWORD_LENGTH)
            };
            _checks.OnStateChange += state => OnIceConnectionStateChange?.Invoke(state);
        }

        /// <summary>
        /// We've been given the green light to start the ICE candidate gathering process.
        /// This could include contacting external STUN and TURN servers. Events will 
        /// be fired as each ICE is identified and as the gathering state machine changes
        /// state.
        /// </summary>
        public void StartGathering()
        {
            if (!_closed && IceGatheringState == RTCIceGatheringState.@new)
            {
                _checks.StartedAt = _clock();

                // Start listening on the UDP socket.
                base.Start();
                StartTcpRtpReceiver();

                if (_gatherer.Start(RtpSocket))
                {
                    StartTimer(ref _processIceServersTimer, CheckIceServers, 0, Ta);
                }

                StartTimer(ref _connectivityChecksTimer, DoConnectivityCheck, 0, Ta);
            }
        }

        /// <summary>
        /// Starts one of the channel's timers in place of the one before it, which is stopped. The callback is
        /// given the timer it belongs to: one still running for a timer that has since been replaced, as by an ICE
        /// restart, can tell, and leaves the new one alone. A closed channel starts none.
        /// </summary>
        /// <param name="timer">The channel's field for the timer.</param>
        /// <param name="callback">The timer's callback, given its own timer.</param>
        /// <param name="dueTime">The delay before the first callback, in milliseconds.</param>
        /// <param name="period">The period of the callbacks, in milliseconds.</param>
        private void StartTimer(ref Timer timer, Action<Timer> callback, int dueTime, int period)
        {
            lock (_timersLock)
            {
                timer?.Dispose();

                if (_closed)
                {
                    return;
                }

                // The callback can't run before the Change below, by which time own is set, and the field
                // holds the timer before it first runs.
                Timer own = null;
                own = new Timer(_ => callback(own), null, Timeout.Infinite, Timeout.Infinite);
                timer = own;
                own.Change(dueTime, period);
            }
        }

        /// <summary>
        /// Stops the channel's timers, for an ICE restart or <see cref="Close"/>.
        /// </summary>
        private void StopTimers()
        {
            lock (_timersLock)
            {
                _connectivityChecksTimer?.Dispose();
                _processIceServersTimer?.Dispose();
                _refreshTurnTimer?.Dispose();
                _refreshTurnTimer = null;
            }
        }

        protected void StartTcpRtpReceiver()
        {
            if (_iceServerConnections.StartReceivers())
            {
                logger.LogDebug("RTPIceChannel TCP for {LocalEndPoint} started.", RtpSocket.LocalEndPoint);
            }
        }

        protected void CloseTcp(string reason) => _iceServerConnections.Close(reason);

        protected void CloseTcp(IceTcpReceiver target, string reason) => IceServerConnections.CloseReceiver(target, reason);

        /// <summary>
        /// Set the ICE credentials that have been supplied by the remote peer. Once these
        /// are set the connectivity checks should be able to commence.
        /// </summary>
        /// <param name="username">The remote peer's ICE username.</param>
        /// <param name="password">The remote peer's ICE password.</param>
        public void SetRemoteCredentials(string username, string password)
        {
            logger.LogDebug("RTP ICE Channel remote credentials set.");

            bool isRemoteRestart = _remoteCandidates.SetCredentials(username, password);

            if (isRemoteRestart && IceConnectionState != RTCIceConnectionState.@new)
            {
                // The local credentials stay as they are, the remote peer already has them. The
                // checks start again with the new remote ones.
                logger.LogDebug("RTP ICE Channel remote credentials changed, restarting the connectivity checks.");
                RestartChecks();
            }
            else if (IceConnectionState == RTCIceConnectionState.@new)
            {
                // A potential race condition exists here. The remote peer can send a binding request that
                // results in the ICE channel connecting BEFORE the remote credentials get set. Since the goal
                // is to connect ICE as quickly as possible it does not seem sensible to force a wait for the
                // remote credentials to be set. The credentials will still be used on STUN binding requests
                // sent on the connected ICE channel. In the case of WebRTC transport confidentiality is still
                // preserved since the DTLS negotiation will sill need to check the certificate fingerprint in
                // supplied by the remote offer.

                _checklist.Start();

                // Once the remote party's ICE credentials are known connection checking can 
                // commence immediately as candidates trickle in.
                _checks.SetState(RTCIceConnectionState.checking);
            }
        }

        /// <summary>
        /// Closes the RTP ICE Channel and stops any further connectivity checks.
        /// </summary>
        public void Close()
        {
            if (!_closed)
            {
                logger.LogDebug("RtpIceChannel for {RTPLocalEndPoint} closed.", base.RTPLocalEndPoint);
                _closed = true;
                _checks.Close();
                StopTimers();

                // The TCP and TLS send queues are left running: a peer connection closes this before its
                // DTLS close_notify and RTCP BYE are sent, and over a TURN server reached by TCP those go
                // through a queue. They stop when the channel's sockets close, see CloseTcp.
            }
        }

        /// <summary>
        /// Adds a remote ICE candidate to the RTP ICE Channel.
        /// </summary>
        /// <param name="candidate">An ICE candidate from the remote party.</param>
        public void AddRemoteCandidate(RTCIceCandidate candidate) => _remoteCandidates.Add(candidate);

        /// <summary>
        /// Returns true if <paramref name="remoteEP"/> matches the address and port of any known
        /// remote ICE candidate, i.e. the candidates advertised in the remote SDP plus any
        /// peer-reflexive candidates discovered via authenticated STUN connectivity checks.
        ///
        /// Used by <see cref="RTCPeerConnection.OnRTPDataReceived"/> to filter incoming non-STUN
        /// (DTLS / RTP / RTCP) traffic. Restricting to known peer endpoints blocks an off-path
        /// attacker who guesses the local port from flooding DTLS ClientHello packets (issue #1559),
        /// while still accepting media that legitimately arrives from a valid-but-not-yet-nominated
        /// pair, an asymmetric relay path or a peer-reflexive source during ICE negotiation
        /// (issue #1731). The nominated pair is only the correct set for *sending*; inbound media can
        /// arrive from any of the peer's candidates, mirroring how libwebrtc demuxes (a Connection
        /// per remote candidate, not just the selected one).
        ///
        /// For TURN-relayed candidates the receive path in <see cref="RTPChannel"/> already rewrites
        /// the source from the TURN server's address to the peer's apparent address (XOR-PEER-ADDRESS),
        /// so host and relay pairs compare the same way.
        /// </summary>
        internal bool IsKnownRemoteEndPoint(IPEndPoint remoteEP)
        {
            // The source translator (hairpin reconciliation, the same one used when canonicalising
            // peer-reflexive candidates) transforms the observed source, so it has to stay per packet.
            return remoteEP != null && _remoteCandidates.IsKnownEndPoint(RemoteEndpointTranslator?.Invoke(remoteEP) ?? remoteEP);
        }

        /// <summary>
        /// Whether ICE has authenticated <paramref name="remoteEP"/> as one of the remote peer's
        /// addresses: a checklist pair to it has passed one of our connectivity checks, or the peer has
        /// sent an authenticated binding request (USERNAME and MESSAGE-INTEGRITY checked) from it.
        ///
        /// An ICE agent is to be prepared to receive media on any of its candidates, not only the
        /// nominated pair's (RFC 8445 Section 12.2), and the peer's choice of pair need not match this
        /// end's. Chrome on a host with several network adapters is one case: ICE nominates one of its
        /// addresses, then its RTP arrives from another. The media stream uses this to accept that RTP
        /// rather than turning it away as from an unrecognised end point.
        ///
        /// Stricter than <see cref="IsKnownRemoteEndPoint"/>: a candidate the peer has only advertised,
        /// which nothing has checked yet, doesn't count. An ICE restart clears the checklist, and with
        /// it every end point authenticated before the restart.
        /// </summary>
        /// <param name="remoteEP">The end point an RTP packet was received from.</param>
        /// <returns>True if a checklist pair to the end point has been authenticated by ICE.</returns>
        internal override bool IsAuthenticatedRemoteEndPoint(IPEndPoint remoteEP)
        {
            if (remoteEP == null)
            {
                return false;
            }

            // Matched the same way as a binding request (IceChecklist.FindForBindingRequest): on the
            // source as received, or as the hairpin translator maps it.
            var receivedEP = IceRemoteCandidates.NormaliseIPv4Mapped(remoteEP);
            var canonicalEP = IceRemoteCandidates.NormaliseIPv4Mapped(RemoteEndpointTranslator?.Invoke(remoteEP) ?? remoteEP);

            return _checklist.IsAuthenticated(receivedEP, canonicalEP);
        }

        /// <summary>
        /// Restarts ICE for this RTP ICE Channel (RFC 8445 Section 9): new local credentials, new
        /// local candidates and a new checklist. The connectivity checks start once the remote
        /// peer's credentials are set with <see cref="SetRemoteCredentials"/>.
        /// </summary>
        /// <remarks>
        /// The nominated entry is kept until the restart nominates a new one, so media can go on
        /// using it meanwhile. So are the remote candidates, as the source address filter
        /// (<see cref="IsKnownRemoteEndPoint"/>) has to go on letting that media through, but the new
        /// checklist only pairs the candidates of the restart's ICE generation.
        /// The ICE role is kept: RFC 8445 Sections 6.1.1 and 9 say it isn't determined again in a
        /// restart. A peer that does determine it again, as libwebrtc does unless its
        /// redetermine_role_on_ice_restart setting is off, can claim the same role as this end, and the
        /// role conflict that follows is repaired by the tiebreakers (RFC 8445 Section 7.3.1.1).
        /// The ICE servers are used again for the restart's server reflexive and relay candidates, see
        /// <see cref="IceGatherer.Restart"/>.
        /// </remarks>
        public void Restart()
        {
            // Reset the session state. A callback of these timers may still be running, and stops only its own
            // timer, not the ones StartGathering starts for the restart (see StartTimer).
            StopTimers();

            _checks.LocalUsernameFragment = Crypto.GetRandomString(ICE_UFRAG_LENGTH);
            _checks.LocalPassword = Crypto.GetRandomString(ICE_PASSWORD_LENGTH);
            _checklist.LocalCandidate.usernameFragment = LocalIceUser;
            _remoteCandidates.AwaitRestartCredentials();

            _gatherer.UsernameFragment = LocalIceUser;

            _checks.Reset();
            _gatherer.Restart();
            _checks.ResetState();

            StartGathering();
        }

        /// <summary>
        /// The TURN server a relayed STUN message came through. It's known for one received on this
        /// channel's sockets (see <see cref="OnRTPPacketReceived"/>); for one handed to
        /// <see cref="ProcessStunMessage(STUNMessage, IPEndPoint, bool)"/> it's taken to be the first with
        /// a relay candidate or, during an ICE restart before the restart's relay candidates are gathered,
        /// with an allocation, as when only one TURN server is used.
        /// </summary>
        private IceServer GetRelayServer(IceServer relayedBy) =>
            relayedBy ??
            _gatherer.RelayCandidates.FirstOrDefault()?.IceServer ??
            _gatherer.Resolver.IceServers.Values.FirstOrDefault(x => x.IsTurn && x.RelayEndPoint != null);

        /// <summary>
        /// The TURN server a packet came from, by the socket it came on and where from, or null if it's
        /// none of them. The pair in use can be on a server that a restart has replaced.
        /// </summary>
        /// <remarks>
        /// TURN servers reached over UDP and over TCP can share an address and port (Cloudflare's do), so
        /// the socket says which: a datagram on the RTP socket is from a UDP server, a message on a TCP
        /// connection from the server the connection is to, and one from a TLS connection's read loop
        /// (which passes no receiver) from a TLS server.
        /// </remarks>
        private IceServer FindRelayingServer(UdpReceiver receiver, IPEndPoint from)
        {
            foreach (var server in _gatherer.Resolver.IceServers.Values)
            {
                if (IsFromServer(server, receiver, from))
                {
                    return server;
                }
            }

            var serverInUse = NominatedEntry?.LocalCandidate?.IceServer;
            return serverInUse != null && IsFromServer(serverInUse, receiver, from) ? serverInUse : null;
        }

        /// <summary>
        /// Whether a packet came from a TURN server, by the socket it came on and where from.
        /// </summary>
        private bool IsFromServer(IceServer server, UdpReceiver receiver, IPEndPoint from)
        {
            if (!server.IsTurn)
            {
                return false;
            }

            if (receiver is IceTcpReceiver)
            {
                // A TCP connection's receive doesn't give the far end's address, but it is the server's
                // connection.
                return _iceServerConnections.IsReceiverFor(server._uri, receiver);
            }

            return (receiver == null ? server.Uri.Scheme == STUNSchemesEnum.turns : server.IsUdp) &&
                IsSameEndPoint(from, server.ServerEndPoint);
        }

        /// <summary>
        /// Starts the connectivity checks again with a new checklist, for an ICE restart started by
        /// the remote peer alone. The local credentials and candidates are kept.
        /// </summary>
        private void RestartChecks()
        {
            _checks.Reset();
            _checklist.Start();

            if (IceGatheringState != RTCIceGatheringState.@new && !_closed)
            {
                // Once connected the timer runs at the slower connected check period, and once
                // failed it has been disposed.
                StartTimer(ref _connectivityChecksTimer, DoConnectivityCheck, 0, Ta);
            }

            if (IceConnectionState != RTCIceConnectionState.checking)
            {
                _checks.SetState(RTCIceConnectionState.checking);
            }
        }

        /// <summary>
        /// Whether the remote peer has indicated end-of-candidates for the current ICE generation
        /// (RFC 8838 Section 14). Candidates it trickles after that are ignored. An ICE restart
        /// clears it.
        /// </summary>
        internal bool RemoteEndOfCandidates => _remoteCandidates.EndOfCandidates;

        /// <summary>
        /// Records the remote peer's end-of-candidates indication (RFC 8838 Section 14).
        /// </summary>
        /// <remarks>
        /// Until it, the remote peer may still trickle candidates, so a checklist whose entries have
        /// all failed keeps running (RFC 8838 Section 8). With it, such a checklist fails once local
        /// gathering is complete and no remote candidate is still waiting to be paired (an mDNS name
        /// being resolved, say). A peer that never sends one gets the failed timeout,
        /// <see cref="FAILED_TIMEOUT_PERIOD"/> from the start of the checks. An empty checklist is given
        /// the failed timeout either way, as a remote peer whose candidates can't be used, mDNS host
        /// names say, can still connect with a peer reflexive candidate learnt from its checks, which
        /// arrive after its end-of-candidates when it gathered quickly.
        /// </remarks>
        /// <param name="usernameFragment">The username fragment the indication is for, null if it
        /// doesn't say. An indication for credentials other than the current remote ones is
        /// ignored: it is for an ICE generation still to come.</param>
        internal void SetRemoteEndOfCandidates(string usernameFragment) => _remoteCandidates.SetEndOfCandidates(usernameFragment);

        /// <summary>
        /// Whether a remote username fragment is one the remote peer used before an ICE restart. A
        /// candidate with it belongs to an earlier ICE generation. A username fragment that has not
        /// been seen yet may belong to a remote description still to be set.
        /// </summary>
        internal bool IsPreviousRemoteIceUser(string usernameFragment) => _remoteCandidates.IsPreviousUsernameFragment(usernameFragment);

        private void RefreshTurn(Timer own)
        {
            try
            {
                if (_closed || IsReplaced(own, _refreshTurnTimer))
                {
                    return;
                }

                // The allocation the pair in use is relayed by. The others are left to expire: an ICE
                // restart confirms any it keeps, and allocates again for one that has. A pair that isn't
                // relayed by one of ours has nothing to refresh, though the remote peer may nominate one
                // that is later, so the timer goes on. The pair is read once, as a renomination while this
                // runs moves NominatedEntry.
                var nominatedEntry = NominatedEntry;
                var relay = nominatedEntry?.Relay;
                if (relay != null)
                {
                    nominatedEntry.SetRelayPeerStatus(relay.KeepAlive(nominatedEntry.RemoteCandidate.DestinationEndPoint));
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception in {Method}.", nameof(RefreshTurn));
            }
        }

        /// <summary>
        /// Checks the ICE servers, until gathering is complete. A pair can connect before that: the servers
        /// that haven't answered yet still have their time to, or the gathering state would never be complete.
        /// </summary>
        /// <param name="own">The timer this callback belongs to.</param>
        private void CheckIceServers(Timer own)
        {
            if (IsReplaced(own, _processIceServersTimer))
            {
                return;
            }

            if (_closed || IceGatheringState == RTCIceGatheringState.complete)
            {
                logger.LogDebug("ICE RTP channel stopping ICE server checks in gathering state {IceGatheringState} and connection state {IceConnectionState}.", IceGatheringState, IceConnectionState);
                StopIceServerChecks(own);
                return;
            }

            if (!(IceConnectionState == RTCIceConnectionState.@new || IceConnectionState == RTCIceConnectionState.checking))
            {
                // The pair in use may be relayed, and its allocation can't wait for the other servers.
                StartTurnRefresh(own);
            }

            _gatherer.CheckServers();
        }

        /// <summary>
        /// Stops the ICE server checks once gathering is over, and starts refreshing the TURN allocation in use,
        /// if that hasn't been started. The callback that decided to stop may have found gathering over before an
        /// ICE restart that has since started the restart's own checks: then it stops only its own timer, and the
        /// restart's checks go on.
        /// </summary>
        /// <param name="own">The ICE server checks timer of the callback that stops them.</param>
        internal void StopIceServerChecks(Timer own)
        {
            own.Dispose();
            StartTurnRefresh(own);
        }

        /// <summary>
        /// Starts refreshing the TURN allocation in use, unless it has been or a restart has replaced the
        /// callback's timer. Checking that its timer is still the channel's, and starting the refresh, are one
        /// step under <see cref="_timersLock"/>, which the restart holds too to replace the timers.
        /// </summary>
        /// <param name="own">The ICE server checks timer of the callback.</param>
        private void StartTurnRefresh(Timer own)
        {
            lock (_timersLock)
            {
                if (own == _processIceServersTimer && _refreshTurnTimer == null && !_closed)
                {
                    StartTimer(ref _refreshTurnTimer, RefreshTurn, 0, 2000);
                }
            }
        }

        /// <summary>
        /// Whether a timer callback's own timer has been replaced, as by an ICE restart, and so has nothing more to
        /// do. Its timer was stopped when it was replaced, and the callback is the last it runs.
        /// </summary>
        /// <param name="own">The timer the callback belongs to.</param>
        /// <param name="current">The channel's timer for the same job.</param>
        private static bool IsReplaced(Timer own, Timer current) => !ReferenceEquals(own, current);

        /// <summary>
        /// Pairs a relay candidate just gathered with the remote candidates of this ICE generation.
        /// </summary>
        private async Task PairRelayCandidate(RTCIceCandidate relayCandidate)
        {
            foreach (var remoteCandidate in _remoteCandidates.GetGeneration())
            {
                await _checklist.PairAsync(remoteCandidate, relayCandidate).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Whether a local candidate can send to an address: whether its socket, or its relay, has the address's
        /// family and, for IPv6, the OS has a route to it.
        /// </summary>
        private bool CanReach(RTCIceCandidate localCandidate, IPAddress address)
        {
            bool isIPv6 = address.AddressFamily == AddressFamily.InterNetworkV6;

            if (localCandidate.type == RTCIceCandidateType.relay)
            {
                return localCandidate.DestinationEndPoint.AddressFamily == address.AddressFamily;
            }

            if (!base.IsDualMode && RtpSocket.AddressFamily != address.AddressFamily)
            {
                return false;
            }

            if (isIPv6 && !address.IsIPv4MappedToIPv6 && !HasRouteToIPv6(address))
            {
                // An IPv6 socket alone doesn't mean the remote IPv6 address can be reached. Without a route
                // every check on the pair fails with a network unreachable error, so don't create it.
                logger.LogDebug("RTP ICE Channel not pairing a remote candidate at {Address}, no route to its IPv6 address.", address);
                return false;
            }

            return true;
        }

        /// <summary>
        /// The periodic logic to run to establish or monitor an ICE connection.
        /// </summary>
        /// <param name="own">The timer this callback belongs to. An ICE restart replaces it, and then this
        /// callback, if still running, stops only its own timer, not the restart's.</param>
        private void DoConnectivityCheck(Timer own)
        {
            if (_closed || IsReplaced(own, _connectivityChecksTimer))
            {
                return;
            }

            if (!_checks.Run())
            {
                own.Dispose();
                return;
            }

            if (_checks.NextRunDelay is int delay)
            {
                lock (_timersLock)
                {
                    if (!_closed && !IsReplaced(own, _connectivityChecksTimer))
                    {
                        try
                        {
                            own.Change(delay, delay);
                        }
                        catch (ObjectDisposedException)
                        {
                            // A restart or close has stopped the timer and is still to replace it.
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Processes a received STUN request or response.
        /// </summary>
        /// <remarks>
        /// Actions to take on a successful STUN response https://tools.ietf.org/html/rfc8445#section-7.2.5.3
        /// - Discover peer reflexive remote candidates as per https://tools.ietf.org/html/rfc8445#section-7.2.5.3.1.
        /// - Construct a valid pair which means match a candidate pair in the check list and mark it as valid (since a successful STUN exchange 
        ///   has now taken place on it). A new entry may need to be created for this pair for a peer reflexive candidate.
        /// - Update state of candidate pair that generated the check to Succeeded.
        /// - If the controlling candidate set the USE_CANDIDATE attribute then the ICE agent that receives the successful response sets the nominated
        ///   flag of the pair to true. Once the nominated flag is set it concludes the ICE processing for that component.
        /// </remarks>
        /// <param name="stunMessage">The STUN message received.</param>
        /// <param name="remoteEndPoint">The remote end point the STUN packet was received from.</param>
        /// <param name="wasRelayed">True if a TURN server relayed it. With more than one, a relayed binding
        /// request is taken to have come through the first with a relay candidate: the channel's own
        /// sockets know which, see <see cref="OnRTPPacketReceived"/>.</param>
        public Task ProcessStunMessage(STUNMessage stunMessage, IPEndPoint remoteEndPoint, bool wasRelayed) =>
            ProcessStunMessage(stunMessage, remoteEndPoint, wasRelayed, null);

        /// <summary>
        /// Whether a STUN message is a TURN server's response to a request about a peer.
        /// </summary>
        private static bool IsTurnPeerResponse(STUNMessageTypesEnum type) =>
            type == STUNMessageTypesEnum.CreatePermissionSuccessResponse ||
            type == STUNMessageTypesEnum.CreatePermissionErrorResponse ||
            type == STUNMessageTypesEnum.ChannelBindSuccessResponse ||
            type == STUNMessageTypesEnum.ChannelBindErrorResponse;

        /// <summary>
        /// Processes a received STUN request or response, with the TURN server that relayed it if that's
        /// known.
        /// </summary>
        internal async Task ProcessStunMessage(STUNMessage stunMessage, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayedBy)
        {
            if (_closed)
            {
                return;
            }

            remoteEndPoint = (!remoteEndPoint.Address.IsIPv4MappedToIPv6) ? remoteEndPoint : new IPEndPoint(remoteEndPoint.Address.MapToIPv4(), remoteEndPoint.Port);

            if (IsTurnPeerResponse(stunMessage.Header.MessageType))
            {
                // Matched to the request awaiting it. No response to a request of ours comes from a peer
                // through a relay. The pair in use can be on a server that a restart has replaced.
                if (wasRelayed || !(
                    _gatherer.Resolver.IceServers.Values.Any(x => x.Allocation.GotPeerResponse(stunMessage, remoteEndPoint)) ||
                    NominatedEntry?.LocalCandidate?.IceServer?.Allocation.GotPeerResponse(stunMessage, remoteEndPoint) == true))
                {
                    logger.LogDebug("ICE RTP channel received a TURN {MessageType} that didn't match a request.", stunMessage.Header.MessageType);
                }
                return;
            }

            // Check if the  STUN message is for an ICE server check.
            var iceServer = _gatherer.FindServer(stunMessage.Header.TransactionId);
            if (iceServer != null)
            {
                await _gatherer.GotResponse(iceServer, stunMessage, remoteEndPoint).ConfigureAwait(false);
            }
            else
            {
                // If the STUN message isn't for an ICE server then it needs to be matched against a remote
                // candidate and a checklist entry and if no match a "peer reflexive" candidate may need to
                // be created.
                if (stunMessage.Header.MessageType == STUNMessageTypesEnum.BindingRequest)
                {
                    _checks.GotBindingRequest(stunMessage, remoteEndPoint, wasRelayed, wasRelayed ? GetRelayServer(relayedBy) : null);
                }
                else if (stunMessage.Header.MessageClass == STUNClassTypesEnum.ErrorResponse ||
                         stunMessage.Header.MessageClass == STUNClassTypesEnum.SuccessResponse)
                {
                    _checks.GotResponse(stunMessage, remoteEndPoint);
                }
                else
                {
                    logger.LogWarning("ICE RTP channel received an unexpected STUN message {MessageType} from {RemoteEndPoint}.\nJson: {StunMessage}", stunMessage.Header.MessageType, remoteEndPoint, stunMessage);
                }
            }
        }

        /// <summary>
        /// The tiebreaker this agent claims its role with (RFC 8445 Section 16.1). A role conflict answered
        /// with a 487 changes it (RFC 8445 Section 7.2.5.1).
        /// </summary>
        internal ulong IceTiebreaker => _checklist.Tiebreaker;

        /// <summary>
        /// Sends a request to a STUN or TURN server, with credentials if the server has asked for them, from
        /// the RTP socket or over the TCP or TLS connection to it. Every request to a server goes through
        /// here; data for a peer goes through
        /// <see cref="TurnClientAllocation.SendTo"/>.
        /// </summary>
        /// <param name="iceServer">The server.</param>
        /// <param name="request">The request, without credentials, which are added to it.</param>
        /// <returns>The result of the send, not the server's response.</returns>
        private SocketError SendToServer(IceServer iceServer, STUNMessage request)
        {
            byte[] requestBytes = iceServer.GetAuthenticatedStunRequest(request);

            var sendResult = iceServer.Protocol == ProtocolType.Tcp ?
                                SendOverTCP(iceServer, requestBytes) :
                                base.Send(RTPChannelSocketsEnum.RTP, iceServer.ServerEndPoint, requestBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending {MessageType} request to ICE server {Uri} at {ServerEndPoint}. {SendResult}.",
                    request.Header.MessageType, iceServer._uri, iceServer.ServerEndPoint, sendResult);
            }
            else
            {
                OnStunMessageSent?.Invoke(request, iceServer.ServerEndPoint, false);
            }

            return sendResult;
        }

        /// <summary>
        /// Sends a request to a TURN or STUN server over the TCP or TLS connection to it. The message is
        /// queued, and sent as soon as the connection has been made, which the first one starts, and can
        /// take it: see <see cref="TurnTcpSendQueue"/>. It's never dropped for want of time.
        /// </summary>
        /// <param name="iceServer">The server.</param>
        /// <param name="buffer">The message, framed for the server.</param>
        /// <returns>The result of queueing the message, or why an earlier one couldn't be sent: the
        /// connection couldn't be made, or has been lost. Like a datagram's, success says nothing
        /// about whether the message arrives.</returns>
        protected virtual SocketError SendOverTCP(IceServer iceServer, byte[] buffer)
        {
            return _iceServerConnections.Send(iceServer, buffer, false);
        }

        SocketError ITurnAllocationHost.SendToServer(IceServer server, STUNMessage request) => SendToServer(server, request);

        SocketError ITurnAllocationHost.SendRelayed(IceServer server, byte[] message, bool isMedia, STUNMessage indication)
        {
            var relayEndPoint = server.ServerEndPoint;

            var sendResult = server.Protocol == ProtocolType.Tcp ?
                _iceServerConnections.Send(server, message, isMedia) :
                base.Send(RTPChannelSocketsEnum.RTP, relayEndPoint, message);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending TURN relay request to TURN server at {RelayEndPoint}. {SendResult}.", relayEndPoint, sendResult);
            }
            else if (indication != null)
            {
                OnStunMessageSent?.Invoke(indication, relayEndPoint, true);
            }

            return sendResult;
        }

        bool ITurnAllocationHost.TryTakeChannelNumber(TurnClientAllocation allocation, out ushort channelNumber)
        {
            int number = Interlocked.Increment(ref _lastChannelNumber);
            channelNumber = (ushort)number;
            return number <= TurnChannelData.MAX_CHANNEL_NUMBER && _turnChannels.TryAdd(channelNumber, allocation);
        }

        /// <summary>
        /// Every pair to the peer's address through the relay is told: those waiting for the TURN server's
        /// answer can be checked, or have failed.
        /// </summary>
        void ITurnAllocationHost.RelayPeerStateChanged(TurnClientAllocation allocation, IPAddress peer, RelayPeerStatus status)
        {
            _checklist.RelayPeerStateChanged(allocation, peer, status);
        }

        IPEndPoint IIceChecksHost.LocalEndPoint => base.RTPLocalEndPoint;

        SocketError IIceChecksHost.Send(IPEndPoint remoteEndPoint, byte[] packet) =>
            base.Send(RTPChannelSocketsEnum.RTP, remoteEndPoint, packet);

        SocketError IIceChecksHost.SendToPeer(IPEndPoint remoteEndPoint, byte[] packet) =>
            Send(RTPChannelSocketsEnum.RTP, remoteEndPoint, packet);

        void IIceChecksHost.StunMessageSent(STUNMessage message, IPEndPoint remoteEndPoint, bool wasRelayed) =>
            OnStunMessageSent?.Invoke(message, remoteEndPoint, wasRelayed);

        IPEndPoint IIceChecksHost.TranslateRemoteEndPoint(IPEndPoint remoteEndPoint) =>
            RemoteEndpointTranslator?.Invoke(remoteEndPoint) ?? remoteEndPoint;

        /// <summary>
        /// Takes what a TURN server relays, in ChannelData or a Data indication, off the RTP socket or a TCP
        /// or TLS connection to the server, and passes on the data in it as if it had come from the peer,
        /// with the server it came through: a binding request is answered through that server, and paired
        /// with its relay candidate.
        /// </summary>
        protected override void OnRTPPacketReceived(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
        {
            if (packet != null && packet.Length >= TurnChannelData.HEADER_LENGTH && TurnChannelData.IsChannelData(packet[0]))
            {
                GotChannelData(receiver, localPort, remoteEndPoint, packet);
            }
            else if (packet != null && packet.Length >= RTPHeader.MIN_HEADER_LEN && packet[0] == 0x00 && packet[1] == 0x17)
            {
                GotDataIndication(receiver, localPort, remoteEndPoint, packet);
            }
            else
            {
                base.OnRTPPacketReceived(receiver, localPort, remoteEndPoint, packet);
            }
        }

        /// <summary>
        /// Processes a STUN message for ICE, then raises the event for it.
        /// </summary>
        internal override void GotStunMessage(STUNMessage stunMessage, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayedBy)
        {
            _ = ProcessStunMessage(stunMessage, remoteEndPoint, wasRelayed, relayedBy);
            base.GotStunMessage(stunMessage, remoteEndPoint, wasRelayed, relayedBy);
        }

        /// <summary>
        /// Unwraps a TURN Data indication (RFC 8656 Section 11.4). Only one from a TURN server is accepted:
        /// it names the peer its data came from, so a peer sending one straight to the RTP socket could
        /// otherwise pass its data off as another's.
        /// </summary>
        private void GotDataIndication(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
        {
            var server = FindRelayingServer(receiver, remoteEndPoint);
            if (server == null)
            {
                logger.LogDebug("ICE RTP channel dropped a TURN Data indication from {RemoteEndPoint}, which isn't a TURN server.", remoteEndPoint);
                return;
            }

            if (TryUnwrapDataIndication(ref remoteEndPoint, ref packet))
            {
                DispatchReceivedPacket(localPort, remoteEndPoint, packet, true, server);
            }
        }

        /// <summary>
        /// Unwraps TURN ChannelData (RFC 8656 Section 12.6). Only a channel this end bound is accepted,
        /// and only from the TURN server it's on: ChannelData says which peer data came from by its
        /// channel number alone, so a peer sending it straight to the RTP socket could otherwise pass its
        /// data off as another's.
        /// </summary>
        private void GotChannelData(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
        {
            if (!TurnChannelData.TryParse(packet, out var channelNumber, out var data))
            {
                logger.LogDebug("ICE RTP channel dropped TURN ChannelData from {RemoteEndPoint} shorter than its length.", remoteEndPoint);
                return;
            }

            var peer = _turnChannels.TryGetValue(channelNumber, out var allocation) ? allocation.GetChannelPeer(channelNumber) : null;
            if (peer == null)
            {
                // A channel that was never bound: silently discarded (RFC 8656 Section 12.6).
                return;
            }

            if (!IsFromServer(allocation.Server, receiver, remoteEndPoint))
            {
                logger.LogDebug("ICE RTP channel dropped TURN ChannelData for channel 0x{ChannelNumber:X4} from {RemoteEndPoint}, which isn't its TURN server.", (int)channelNumber, remoteEndPoint);
                return;
            }

            // The same limit as for the data in a Data indication: nothing shorter can be any of the
            // packets multiplexed on the channel.
            if (data.Length < RTPHeader.MIN_HEADER_LEN)
            {
                logger.LogDebug("ICE RTP channel dropped TURN ChannelData for channel 0x{ChannelNumber:X4} with {Length} bytes of data.", (int)channelNumber, data.Length);
                return;
            }

            DispatchReceivedPacket(localPort, peer, data, true, allocation.Server);
        }

        /// <summary>
        /// Ends an asynchronous send on a TCP socket to a TURN or STUN server.
        /// </summary>
        /// <remarks>
        /// The channel no longer sends that way, so doesn't call this: messages to a server over TCP or
        /// TLS go through a <see cref="TurnTcpSendQueue"/>. It's kept for subclasses that do.
        /// </remarks>
        protected virtual void EndSendToTCP(IAsyncResult ar)
        {
            try
            {
                Socket sendSocket = (Socket)ar.AsyncState;
                int bytesSent = sendSocket.EndSendTo(ar);
            }
            catch (SocketException sockExcp)
            {
                // Socket errors do not trigger a close. The reason being that there are genuine situations that can cause them during
                // normal RTP operation. For example:
                // - the RTP connection may start sending before the remote socket starts listening,
                // - an on hold, transfer, etc. operation can change the RTP end point which could result in socket errors from the old
                //   or new socket during the transition.
                logger.LogWarning(sockExcp, "SocketException RTPIceChannel EndSendToTCP ({SocketErrorCode}). {ErrorMessage}", sockExcp.SocketErrorCode, sockExcp.Message);
            }
            catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
            { }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception RTPIceChannel EndSendToTCP. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// Whether a packet is RTP, which can be dropped when it can't be sent in time, rather than RTCP,
        /// DTLS or STUN, which can't. RTP and RTCP have a first byte of 128 to 191 (RFC 7983); RTCP's
        /// second byte, its packet type, is 192 to 223 (RFC 5761 Section 4).
        /// </summary>
        internal static bool IsRtp(byte[] packet) =>
            packet != null && packet.Length >= RTPHeader.MIN_HEADER_LEN &&
            packet[0] >= 128 && packet[0] <= 191 &&
            !(packet[1] >= 192 && packet[1] <= 223);

        /// <summary>
        /// The application's callback to resolve mDNS host names, or null to query for them.
        /// </summary>
        private Func<string, Task<IPAddress[]>> GetMdnsResolver()
        {
            if (MdnsGetAddresses != null)
            {
                if (MdnsResolve != null)
                {
                    logger.LogWarning("RTP ICE channel has both {PrimaryResolver} and {SecondaryResolver} set. Only {SelectedResolver} will be used.",
                        nameof(MdnsGetAddresses), nameof(MdnsResolve), nameof(MdnsGetAddresses));
                }
                return MdnsGetAddresses;
            }

            var mdnsResolve = MdnsResolve;
            if (mdnsResolve == null)
            {
                return null;
            }

            return async name =>
            {
                var address = await mdnsResolve(name).ConfigureAwait(false);
                return address != null ? new IPAddress[] { address } : Array.Empty<IPAddress>();
            };
        }

        /// <summary>
        /// The send method for the RTP ICE channel. The sole purpose of this overload is to package up
        /// sends that need to be relayed via a TURN server. If the connected channel is not a relay then
        /// the send can be passed straight through to the underlying RTP channel.
        /// </summary>
        /// <param name="sendOn">The socket to send on. Can be the RTP or Control socket.</param>
        /// <param name="dstEndPoint">The destination end point to send to.</param>
        /// <param name="buffer">The data to send.</param>
        /// <returns>The result of initiating the send. This result does not reflect anything about
        /// whether the remote party received the packet or not.</returns>
        public override SocketError Send(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, byte[] buffer)
        {
            // The pair in use is read once. A renomination can move it while this runs, from another
            // thread, and a second read could give a pair that isn't relayed (with no ICE server) or is
            // relayed by another server.
            var nominatedEntry = NominatedEntry;
            var relay = nominatedEntry?.Relay;
            var remoteEndPoint = nominatedEntry?.RemoteCandidate?.DestinationEndPoint;

            if (relay != null && remoteEndPoint != null &&
                remoteEndPoint.Address.Equals(dstEndPoint.Address) &&
                remoteEndPoint.Port == dstEndPoint.Port)
            {
                // A TURN relay channel is being used to communicate with the remote peer.
                return relay.SendTo(dstEndPoint, buffer, IsRtp(buffer));
            }
            else
            {
                return base.Send(sendOn, dstEndPoint, buffer);
            }
        }
    }
}
