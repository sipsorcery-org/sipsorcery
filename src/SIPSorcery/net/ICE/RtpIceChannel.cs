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
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Digests;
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
    public partial class RtpIceChannel : RTPChannel
    {
        /// <summary>
        /// The letters of a local username fragment and password. Each letter carries log2(26), about 4.7, bits, so
        /// 6 give 28 and 28 give 131: RFC 8445 section 5.3 asks for at least 24 bits for the username fragment and
        /// 128 for the password.
        /// </summary>
        private const int ICE_UFRAG_LENGTH = 6;
        private const int ICE_PASSWORD_LENGTH = 28;
        private const int MAX_CHECKLIST_ENTRIES = 25;       // Maximum number of entries that can be added to the checklist of candidate pairs.
        private const string MDNS_TLD = ".local";           // Top Level Domain name for multicast lookups as per RFC6762.
        private const int CONNECTED_CHECK_PERIOD = 3;       // The period in seconds to send STUN connectivity checks once connected.
        private const int RENOMINATION_CHECK_INTERVAL_MS = 500; // Minimum spacing of the checks that verify an entry the remote peer nominates once connected.
        private const int RENOMINATION_CHECK_GRACE_MS = 1000;   // How long an entry that has answered before keeps its claim while a check on it is unanswered.
        private const int RENOMINATION_FIRST_CHECK_GRACE_MS = 250; // The same for an entry that never has: a working path answers well within it.
        private const int RENOMINATION_FRESH_MS = CONNECTED_CHECK_PERIOD * 1000; // How recently a candidate must have answered to be moved to.
        private const int STUN_ERROR_BAD_REQUEST = 400;      // RFC 8489 Section 14.8 error codes used in binding error responses.
        private const int STUN_ERROR_UNAUTHENTICATED = 401;
        private const int STUN_ERROR_FORBIDDEN = 403;
        private const int STUN_ERROR_SERVER_ERROR = 500;
        public const string SDP_MID = "0";
        public const int SDP_MLINE_INDEX = 0;

        private static DnsClient.LookupClient _dnsLookupClient;

        public static List<DnsClient.NameServer> DefaultNameServers { get; set; }

        /// <summary>
        /// ICE transaction spacing interval in milliseconds.
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc8445#section-14.
        /// </remarks>
        private const int Ta = 50;

        private static readonly ILogger logger = LogFactory.CreateLogger<RtpIceChannel>();

        /// <summary>
        /// The period in seconds after which a connection will be flagged as disconnected.
        /// </summary>
        public static int DISCONNECTED_TIMEOUT_PERIOD = 8;

        /// <summary>
        /// The period in seconds after which a connection will be flagged as failed.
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
        /// The most RTP, in bytes, waiting to go to a TURN server over TCP or TLS, however recent.
        /// <see cref="TURN_TCP_MAX_MEDIA_DELAY"/> is the limit that normally applies; this one stops a
        /// burst from taking unbounded memory.
        /// </summary>
        private const int TURN_TCP_MAX_MEDIA_BYTES = 256 * 1024;

        /// <summary>
        /// How long after a TURN channel binding is made or refreshed it's refreshed again. A binding
        /// lasts 10 minutes (RFC 8656 Section 12).
        /// </summary>
        private const int TURN_CHANNEL_REFRESH_SECONDS = 300;

        /// <summary>
        /// How long a TURN channel binding is used for after it was last made or refreshed: its 10
        /// minutes, less a margin for a refresh's response to arrive.
        /// </summary>
        private const int TURN_CHANNEL_USE_SECONDS = 570;

        /// <summary>
        /// How long to wait for a response to a ChannelBind request before sending it again.
        /// </summary>
        private const int TURN_CHANNEL_RETRY_SECONDS = 2;

        /// <summary>
        /// How many ChannelBind requests are sent without a response before the channel is given up on
        /// and relayed data goes on in Send indications.
        /// </summary>
        private const int TURN_CHANNEL_MAX_REQUESTS = 5;

        private IPAddress _bindAddress;
        private List<RTCIceServer> _iceServers;
        private RTCIceTransportPolicy _policy;

        private DateTime _startedGatheringAt = DateTime.MinValue;
        private DateTime _connectedAt = DateTime.MinValue;

        internal IceServerResolver _iceServerResolver = new IceServerResolver();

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

        // Tracks one SslStream per TURNS/STUNS server URI so subsequent sends reuse the TLS session.
        private ConcurrentDictionary<STUNUri, SslStream> _tlsStreams = new ConcurrentDictionary<STUNUri, SslStream>();

        // Per-URI write gate. SslStream.Write is NOT thread-safe and throws
        // "another write operation is pending" if two threads (e.g. ICE
        // connectivity checks + TURN permission refreshes + framed SCTP data)
        // race. We also use this to make the lazy handshake atomic.
        private ConcurrentDictionary<STUNUri, SemaphoreSlim> _tlsWriteLocks = new ConcurrentDictionary<STUNUri, SemaphoreSlim>();

        // The application's check of a TURNS/STUNS server's certificate, or null for the default one,
        // IsIceServerCertificateValid.
        private readonly RemoteCertificateValidationCallback _iceServerCertificateValidation;

        /// <summary>
        /// The send side of each TCP or TLS connection to a TURN or STUN server, made on the first send.
        /// Guarded by itself.
        /// </summary>
        private readonly Dictionary<STUNUri, TurnTcpSendQueue> _tcpSendQueues = new Dictionary<STUNUri, TurnTcpSendQueue>();

        /// <summary>
        /// The TURN channels bound, or being bound, to peers, by channel number (RFC 8656 Section 12).
        /// </summary>
        private readonly ConcurrentDictionary<ushort, TurnChannelBinding> _channelBindings = new ConcurrentDictionary<ushort, TurnChannelBinding>();

        /// <summary>
        /// The channel binding for the peer the nominated relay pair sends to, once there is one.
        /// Checked on every relayed send, so kept to hand.
        /// </summary>
        private volatile TurnChannelBinding _mediaChannelBinding;

        private int _nextChannelNumber = TurnChannelData.MIN_CHANNEL_NUMBER;

        public RTCIceComponent Component { get; private set; }

        public RTCIceGatheringState IceGatheringState { get; private set; } = RTCIceGatheringState.@new;

        public RTCIceConnectionState IceConnectionState { get; private set; } = RTCIceConnectionState.@new;

        /// <summary>
        /// True if we are the "controlling" ICE agent (we initiated the communications) or
        /// false if we are the "controlled" agent.
        /// </summary>
        public bool IsController { get; internal set; }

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
                return _candidates.ToList();
            }
        }

        private ConcurrentBag<RTCIceCandidate> _candidates = new ConcurrentBag<RTCIceCandidate>();
        internal ConcurrentBag<RTCIceCandidate> _remoteCandidates = new ConcurrentBag<RTCIceCandidate>();

        // Precomputed, normalised snapshot of the known remote candidate endpoints, read by the
        // per-packet IsKnownRemoteEndPoint filter. The candidate set is read-heavy (per packet) and
        // write-rare (only during ICE negotiation), so the IPv4-mapped IPv6 normalisation is done
        // once here whenever the set or a candidate's resolved endpoint changes; the hot path is then
        // a lock-free hash lookup. The set is immutable once published and rebuilt under the lock.
        private readonly object _remoteCandidatesSnapshotLock = new object();
        private volatile HashSet<IPEndPoint> _knownRemoteEndPoints = new HashSet<IPEndPoint>();

        /// <summary>
        /// A queue of remote ICE candidates that have been added to the session and that
        /// are waiting to be processed to determine if they will create a new checklist entry.
        /// </summary>
        private ConcurrentQueue<RTCIceCandidate> _pendingRemoteCandidates = new ConcurrentQueue<RTCIceCandidate>();

        /// <summary>
        /// The remote candidates of the ICE generations before a restart: every one known when the
        /// restart's checklist starts. That checklist doesn't pair them (RFC 8445 Section 9), while
        /// <see cref="_remoteCandidates"/> keeps them for the source address filter, as media goes on over
        /// the pair in use until the restart nominates another. Compared by reference, RTCIceCandidate
        /// having no equality of its own. Guarded by <see cref="_checklistLock"/>.
        /// </summary>
        private readonly HashSet<RTCIceCandidate> _previousGenerationRemoteCandidates = new HashSet<RTCIceCandidate>();

        /// <summary>
        /// The remote candidates being paired by <see cref="UpdateChecklist"/>, which can wait on an mDNS
        /// or DNS lookup. The checklist isn't failed while any are (RFC 8838 Section 8).
        /// </summary>
        private int _remoteCandidatesBeingPaired;

        /// <summary>
        /// The state of the checklist as the ICE checks are carried out.
        /// </summary>
        internal ChecklistState _checklistState = ChecklistState.Running;

        /// <summary>
        /// The checklist of local and remote candidate pairs
        /// </summary>
        internal List<ChecklistEntry> _checklist = new List<ChecklistEntry>();

        /// <summary>
        /// Whether the OS routing table has a route to an IPv6 remote candidate's address. A host with
        /// IPv6 enabled but no IPv6 Internet access (for example only unique local addresses) would otherwise
        /// pair every remote IPv6 candidate and every check sent on those pairs would fail with a network
        /// unreachable error. Settable for unit tests.
        /// </summary>
        internal Func<IPAddress, bool> HasRouteToIPv6 = destination => NetServices.GetLocalAddressForRemote(destination) != null;

        /// <summary>
        /// Lock to co-ordinate access to the _checklist.
        /// </summary>
        private readonly object _checklistLock = new object();

        /// <summary>
        /// For local candidates this implementation takes a shortcut to reduce complexity. 
        /// The RTP socket will always be bound to one of:
        ///  - IPAddress.IPv6Any [::], 
        ///  - IPAddress.Any 0.0.0.0, or,
        ///  - a specific single IP address. 
        /// As such it's only necessary to create a single checklist entry to cover all local
        /// Host type candidates.
        /// Host candidates must still be generated, based on all local IP addresses, and
        /// will need to be transmitted to the remote peer but they don't need to
        /// be used when populating the checklist.
        /// </summary>
        internal readonly RTCIceCandidate _localChecklistCandidate;

        /// <summary>
        /// The relay candidates to use in the checklist, one for each TURN server that has answered
        /// its Allocate. Every TURN server is used at once, so there may be one reached over UDP and
        /// one over TCP, and the checks decide between them (the UDP one has the higher priority).
        /// Replaced, never changed in place, so it can be read without a lock.
        /// </summary>
        internal volatile RTCIceCandidate[] _relayChecklistCandidates = new RTCIceCandidate[0];

        /// <summary>
        /// Guards adding the candidates from the ICE servers, which answer on their own threads: a
        /// relay candidate per TURN server, and a server reflexive candidate per address.
        /// </summary>
        private readonly object _serverCandidatesLock = new object();

        /// <summary>
        /// The TURN server that relayed the packet this thread is passing on, set around the dispatch of
        /// a TURN Data indication (see <see cref="OnRTPPacketReceived"/>) so that a STUN binding request in
        /// it can be answered through, and paired with the relay candidate of, the server it came by. The
        /// dispatch to the STUN handler is synchronous, so the thread is the packet's.
        /// </summary>
        [ThreadStatic]
        private static IceServer t_relayingServer;

        /// <summary>
        /// When a check on a relayed pair first succeeded while this agent was controlling and a better
        /// relayed pair was still being checked, for <see cref="WaitForBetterRelayedPair"/>.
        /// </summary>
        private DateTime _relayedSuccessAt = DateTime.MinValue;

        /// <summary>
        /// If the connectivity checks are successful this will hold the entry that was 
        /// nominated by the connection check process.
        /// </summary>
        public ChecklistEntry NominatedEntry { get; private set; }

        /// <summary>
        /// A copy of the ICE checklist as it is now: each candidate pair, its state, and the checks
        /// each way on it. For diagnostics, such as saying which of the remote peer's candidates
        /// answered and which never did when ICE fails. The pairs are copied under the checklist's
        /// lock, so the list does not change as it is read; it is empty once the channel is closed.
        /// </summary>
        /// <returns>The candidate pairs, in the checklist's priority order.</returns>
        public IReadOnlyList<IceCandidatePairStats> GetChecklistSnapshot()
        {
            lock (_checklistLock)
            {
                return _checklist.Select(x => new IceCandidatePairStats(x, x == NominatedEntry)).ToList();
            }
        }

        /// <summary>
        /// The RTP packets relayed through a TURN server reached over TCP or TLS that were dropped because
        /// the connection couldn't send them within <see cref="TURN_TCP_MAX_MEDIA_DELAY"/>. A count that
        /// keeps rising means the path to the TURN server can't carry the media at the rate it's sent.
        /// </summary>
        public long TurnTcpMediaPacketsDropped => SumTcpSendQueues(x => x.MediaPacketsDropped);

        /// <summary>
        /// The bytes of the RTP packets counted in <see cref="TurnTcpMediaPacketsDropped"/>, as framed for
        /// the TURN server.
        /// </summary>
        public long TurnTcpMediaBytesDropped => SumTcpSendQueues(x => x.MediaBytesDropped);

        /// <summary>
        /// The TURN channel relayed data to the nominated peer goes in, or null while it goes in Send
        /// indications: before the channel is bound, or if it couldn't be.
        /// </summary>
        internal ushort? MediaChannelNumber
        {
            get
            {
                var binding = _mediaChannelBinding;
                return binding != null && binding.IsUsable(UtcNow) ? binding.ChannelNumber : null;
            }
        }

        private long SumTcpSendQueues(Func<TurnTcpSendQueue, long> count)
        {
            lock (_tcpSendQueues)
            {
                return _tcpSendQueues.Values.Sum(count);
            }
        }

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

        /// <summary>The time now, UTC, by <see cref="Clock"/>.</summary>
        private DateTime UtcNow => _clock();

        /// <summary>
        /// Retransmission timer for STUN transactions, measured in milliseconds.
        /// </summary>
        /// <remarks>
        /// As specified in https://tools.ietf.org/html/rfc8445#section-14.
        /// </remarks>
        internal int RTO
        {
            get
            {
                if (IceGatheringState == RTCIceGatheringState.gathering)
                {
                    return Math.Max(500, Ta * Candidates.Count(x => x.type == RTCIceCandidateType.srflx || x.type == RTCIceCandidateType.relay));
                }
                else
                {
                    lock (_checklistLock)
                    {
                        return Math.Max(500, Ta * (_checklist.Count(x => x.State == ChecklistEntryState.Waiting) + _checklist.Count(x => x.State == ChecklistEntryState.InProgress)));
                    }
                }
            }
        }

        /// <summary>
        /// The local ICE username fragment. An ICE restart replaces it (RFC 8445 Section 9).
        /// </summary>
        public string LocalIceUser { get; private set; }

        /// <summary>
        /// The local ICE password. An ICE restart replaces it (RFC 8445 Section 9).
        /// </summary>
        public string LocalIcePassword { get; private set; }

        public string RemoteIceUser { get; private set; }
        public string RemoteIcePassword { get; private set; }

        /// <summary>
        /// Set by <see cref="Restart"/> until the remote peer's credentials for the restart are set.
        /// Until then the remote credentials are the ones from before the restart, which the remote
        /// peer no longer accepts, and the new ones that replace them are part of this restart rather
        /// than one of the remote peer's.
        /// </summary>
        private volatile bool _restartAwaitingRemoteCredentials;

        /// <summary>
        /// The remote username fragments from before an ICE restart.
        /// </summary>
        private readonly ConcurrentDictionary<string, bool> _previousRemoteIceUsers = new ConcurrentDictionary<string, bool>();

        /// <summary>
        /// Set once the remote peer has indicated end-of-candidates for the current ICE generation
        /// (RFC 8838 Section 14). An ICE restart clears it.
        /// </summary>
        private volatile bool _remoteEndOfCandidates;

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

        private DateTime _checklistStartedAt = DateTime.MinValue;
        private bool _includeAllInterfaceAddresses = false;
        /// <summary>
        /// The tiebreaker sent in the ICE-CONTROLLING or ICE-CONTROLLED attribute of our checks (RFC 8445
        /// Section 16.1), held as a long for Interlocked: see <see cref="IceTiebreaker"/>.
        /// </summary>
        private long _iceTiebreaker;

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

        public Dictionary<STUNUri, Socket> RtpTcpSocketByUri { get; private set; } = new Dictionary<STUNUri, Socket>();

        protected Dictionary<STUNUri, IceTcpReceiver> m_rtpTcpReceiverByUri = new Dictionary<STUNUri, IceTcpReceiver>();

        private bool m_tcpRtpReceiverStarted = false;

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
            _iceServerCertificateValidation = iceServerCertificateValidation;
            _bindAddress = bindAddress;
            Component = component;
            _iceServers = iceServers != null ? new List<RTCIceServer>(iceServers) : null;
            _policy = policy;
            _includeAllInterfaceAddresses = includeAllInterfaceAddresses;
            _readClock = () => _clock();
            _iceServerResolver.Clock = _readClock;
            _iceTiebreaker = (long)Crypto.GetRandomULong();

            LocalIceUser = Crypto.GetRandomString(ICE_UFRAG_LENGTH);
            LocalIcePassword = Crypto.GetRandomString(ICE_PASSWORD_LENGTH);

            base.OnStunMessageReceived += (stunMessage, remoteEndPoint, wasRelayed) =>
            {
                // Raised from OnRTPPacketReceived on this thread, so the relaying server is the packet's.
                _ = ProcessStunMessage(stunMessage, remoteEndPoint, wasRelayed, wasRelayed ? t_relayingServer : null);
            };

            _localChecklistCandidate = new RTCIceCandidate(new RTCIceCandidateInit
            {
                sdpMid = SDP_MID,
                sdpMLineIndex = SDP_MLINE_INDEX,
                usernameFragment = LocalIceUser
            });

            _localChecklistCandidate.SetAddressProperties(
                RTCIceProtocol.udp,
                base.RTPLocalEndPoint.Address,
                (ushort)base.RTPLocalEndPoint.Port,
                RTCIceCandidateType.host,
                null,
                0);

            // For TURN servers reached over TCP/TLS (turn:...?transport=tcp or turns:), open a TCP socket.
            // The whole client<->TURN-server leg rides this single connection: Allocate/Refresh,
            // CreatePermission, the ICE connectivity-check Binding requests, AND the relayed media itself
            // (carried as Send/Data indications or ChannelData) - it's not just signalling.
            // The relay candidate produced is still a UDP candidate, because the allocation requests UDP
            // transport (REQUESTED-TRANSPORT=UDP), so the TURN-server<->peer leg is always UDP regardless
            // of how we reached the server.
            //
            // Classify TCP ICE servers by the parsed transport protocol, not by string-matching the raw
            // URL. This correctly includes secure schemes that imply TCP without an explicit
            // "?transport=" parameter (e.g. "turns:host:443", which defaults to TLS over TCP per
            // RFC 7064/7065). String-matching for "transport=tcp"/"transport=tls" would miss those.
            var tcpIceServers = _iceServers != null ?
                                    _iceServers.FindAll(a =>
                                       a != null &&
                                       a.urls != null &&
                                       STUNUri.TryParse(a.urls, out var tcpUri) &&
                                       tcpUri.Protocol == ProtocolType.Tcp) :
                                    new List<RTCIceServer>();
            var supportTcp = tcpIceServers != null && tcpIceServers.Count > 0;
            if (supportTcp)
            {
                // Init one TCP Socket per IceServer as we need to connect to properly use a TcpSocket (unfortunately).
                RtpTcpSocketByUri = new Dictionary<STUNUri, Socket>();

                // From here on, not from when gathering starts: a channel can be closed before that.
                OnClosed += CloseTcp;

                foreach (var tcpIceServer in tcpIceServers)
                {
                    var serverUrl = tcpIceServer.urls;
                    STUNUri.TryParse(serverUrl, out STUNUri uri);
                    if (uri != null && !RtpTcpSocketByUri.ContainsKey(uri))
                    {

                        if (uri != null)
                        {
                            NetServices.CreateRtpSocket(false, ProtocolType.Tcp, bindAddress, bindPort, rtpPortRange, true, true, out var rtpTcpSocket, out _);

                            if (rtpTcpSocket == null)
                            {
                                throw new ApplicationException("The RTP channel was not able to create an RTP socket.");
                            }

                            ConfigureTurnTcpSocket(rtpTcpSocket, uri);

                            RtpTcpSocketByUri.Add(uri, rtpTcpSocket);
                        }
                    }
                }
            }

            if (_iceServers != null && _iceServers.Count > 0)
            {
                _iceServerResolver.InitialiseIceServers(_iceServers, _policy);
            }

            if (DefaultNameServers != null)
            {
                _dnsLookupClient = new DnsClient.LookupClient(DefaultNameServers.ToArray());
            }
            else
            {
                _dnsLookupClient = new DnsClient.LookupClient();
            }
        }

        /// <summary>
        /// Sets up a socket for a TCP or TLS connection to a TURN or STUN server, which carries the
        /// relayed media as well as the TURN requests. Nagle's algorithm is turned off, as it holds a small
        /// packet back while an earlier one is unacknowledged. The operating system is kept from holding
        /// more than a little unsent data, so what can't be sent at once waits in the channel's own queue,
        /// where stale RTP can be dropped: see <see cref="TurnTcpSendQueue"/>.
        /// </summary>
        /// <param name="socket">The socket, not yet connected.</param>
        /// <param name="uri">The server's URI, for the log.</param>
        internal static void ConfigureTurnTcpSocket(Socket socket, STUNUri uri)
        {
            try
            {
                socket.NoDelay = true;
            }
            catch (SocketException sockExcp)
            {
                logger.LogDebug("RTP ICE channel couldn't turn Nagle's algorithm off for {Uri}. {ErrorMessage}", uri, sockExcp.Message);
            }

            if (TrySetNotSentLowWaterMark(socket, TURN_TCP_NOTSENT_LOWAT))
            {
                logger.LogDebug("RTP ICE channel TCP socket for {Uri} holds at most {LowWaterMark} bytes unsent.", uri, TURN_TCP_NOTSENT_LOWAT);
            }
            else
            {
                // Without TCP_NOTSENT_LOWAT the send buffer is the only limit there is. It's otherwise
                // the size set for an RTP socket, which is a megabyte: over a minute of a voice call.
                try
                {
                    socket.SendBufferSize = TURN_TCP_SEND_BUFFER_SIZE;
                    logger.LogDebug("RTP ICE channel TCP socket for {Uri} has a {SendBufferSize} byte send buffer.", uri, TURN_TCP_SEND_BUFFER_SIZE);
                }
                catch (SocketException sockExcp)
                {
                    logger.LogWarning("RTP ICE channel couldn't set the send buffer size for {Uri}. {ErrorMessage}", uri, sockExcp.Message);
                }
            }
        }

        /// <summary>
        /// Sets TCP_NOTSENT_LOWAT: the system then reports a socket writable only while it holds less
        /// than this much unsent data, however much more its send buffer could take, which it needs for
        /// data in flight. Linux and Android have it, as do Apple's platforms, with different option
        /// numbers; Windows has nothing like it. Setting a raw option needs .NET 5 or later.
        /// </summary>
        /// <returns>True if it was set.</returns>
        private static bool TrySetNotSentLowWaterMark(Socket socket, int bytes)
        {
#if NET5_0_OR_GREATER
            const int IPPROTO_TCP = 6;
            const int LINUX_TCP_NOTSENT_LOWAT = 25;
            const int APPLE_TCP_NOTSENT_LOWAT = 0x201;

            int optionName;
            if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
            {
                optionName = LINUX_TCP_NOTSENT_LOWAT;
            }
            else if (OperatingSystem.IsIOS() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst() || OperatingSystem.IsTvOS())
            {
                optionName = APPLE_TCP_NOTSENT_LOWAT;
            }
            else
            {
                return false;
            }

            try
            {
                socket.SetRawSocketOption(IPPROTO_TCP, optionName, BitConverter.GetBytes(bytes));
                return true;
            }
            catch (Exception excp) when (excp is SocketException || excp is PlatformNotSupportedException)
            {
                logger.LogDebug("RTP ICE channel couldn't set TCP_NOTSENT_LOWAT. {ErrorMessage}", excp.Message);
                return false;
            }
#else
            return false;
#endif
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
                _startedGatheringAt = UtcNow;

                // Start listening on the UDP socket.
                base.Start();
                StartTcpRtpReceiver();

                IceGatheringState = RTCIceGatheringState.gathering;
                OnIceGatheringStateChange?.Invoke(IceGatheringState);

                if (_policy == RTCIceTransportPolicy.all)
                {
                    _candidates = [.. GetHostCandidates()];

                    logger.LogDebug("RTP ICE Channel discovered {CandidateCount} local candidates.", _candidates.Count);
                }
                else if(_policy == RTCIceTransportPolicy.relay)
                {
                    logger.LogDebug("RTP ICE Channel is using a relay only policy, no local candidates will be gathered.");
                }

                if (_iceServerResolver.IceServers?.Count > 0)
                {
                    StartTimer(ref _processIceServersTimer, CheckIceServers, 0, Ta);
                }
                else
                {
                    // If there are no ICE servers then gathering has finished.
                    IceGatheringState = RTCIceGatheringState.complete;
                    OnIceGatheringStateChange?.Invoke(IceGatheringState);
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
            }
        }

        protected void StartTcpRtpReceiver()
        {
            if (!m_tcpRtpReceiverStarted && RtpTcpSocketByUri != null && RtpTcpSocketByUri.Count > 0)
            {
                m_tcpRtpReceiverStarted = true;

                // Create TCP Receivers by Tcp Sockets
                m_rtpTcpReceiverByUri = new Dictionary<STUNUri, IceTcpReceiver>();
                foreach (var pair in RtpTcpSocketByUri)
                {
                    var stunUri = pair.Key;
                    var tcpSocket = pair.Value;

                    // TURNS/STUNS use an SslStream owned by SendOverTCP/StartTlsReadLoop, so the
                    // plain TCP receiver loop must not also try to read from the raw socket.
                    if (stunUri != null && (stunUri.Scheme == STUNSchemesEnum.turns || stunUri.Scheme == STUNSchemesEnum.stuns))
                    {
                        continue;
                    }

                    if (stunUri != null && !m_rtpTcpReceiverByUri.ContainsKey(stunUri) && tcpSocket != null)
                    {
                        var rtpTcpReceiver = new IceTcpReceiver(tcpSocket);

                        Action<string> onClose = (reason) =>
                        {
                            CloseTcp(rtpTcpReceiver, reason);
                        };
                        rtpTcpReceiver.OnPacketReceived += OnRTPPacketReceived;
                        rtpTcpReceiver.OnClosed += onClose;
                        rtpTcpReceiver.BeginReceiveFrom();

                        m_rtpTcpReceiverByUri.Add(stunUri, rtpTcpReceiver);
                    }
                }

                logger.LogDebug("RTPIceChannel TCP for {LocalEndPoint} started.", RtpSocket.LocalEndPoint);
            }
        }

        protected void CloseTcp(string reason)
        {
            if (m_rtpTcpReceiverByUri != null)
            {
                foreach (var pair in m_rtpTcpReceiverByUri)
                {
                    CloseTcp(pair.Value, reason);
                }
            }

            // A receiver closes its socket, but a TLS server's socket has none, nor does any before gathering starts.
            foreach (var tcpSocket in RtpTcpSocketByUri.Values)
            {
                tcpSocket.Close();
            }

            CloseTcpSendQueues();
        }

        /// <summary>
        /// Stops the TCP and TLS send queues, dropping anything they still hold. Their drop counts are kept.
        /// </summary>
        private void CloseTcpSendQueues()
        {
            lock (_tcpSendQueues)
            {
                foreach (var queue in _tcpSendQueues.Values)
                {
                    queue.Dispose();
                }
            }
        }

        protected void CloseTcp(IceTcpReceiver target, string reason)
        {
            try
            {
                if (target != null && !target.IsClosed)
                {
                    target?.Close(null);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception RTPChannel.Close. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// Set the ICE credentials that have been supplied by the remote peer. Once these
        /// are set the connectivity checks should be able to commence.
        /// </summary>
        /// <param name="username">The remote peer's ICE username.</param>
        /// <param name="password">The remote peer's ICE password.</param>
        public void SetRemoteCredentials(string username, string password)
        {
            logger.LogDebug("RTP ICE Channel remote credentials set.");

            bool isChange = RemoteIceUser != null &&
                (username != RemoteIceUser || password != RemoteIcePassword);

            // After Restart() the new remote credentials are this end's restart completing. Otherwise
            // new remote credentials are the remote peer restarting ICE (RFC 9429 Section 5.10).
            bool isRemoteRestart = isChange && !_restartAwaitingRemoteCredentials;
            _restartAwaitingRemoteCredentials = false;

            if (isChange && username != RemoteIceUser)
            {
                _previousRemoteIceUsers.TryAdd(RemoteIceUser, true);
            }

            if (isChange)
            {
                // New remote credentials are a new ICE generation, with candidates of its own.
                _remoteEndOfCandidates = false;
            }

            RemoteIceUser = username;
            RemoteIcePassword = password;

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

                _checklistStartedAt = UtcNow;

                // Once the remote party's ICE credentials are known connection checking can 
                // commence immediately as candidates trickle in.
                IceConnectionState = RTCIceConnectionState.checking;
                OnIceConnectionStateChange?.Invoke(IceConnectionState);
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
        public void AddRemoteCandidate(RTCIceCandidate candidate)
        {
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.address))
            {
                // Note that the way ICE signals the end of the gathering stage is to send
                // an empty candidate or "end-of-candidates" SDP attribute.
                OnIceCandidateError?.Invoke(candidate, "Remote ICE candidate was empty.");
            }
            else if (candidate.component != Component)
            {
                // This occurs if the remote party made an offer and assumed we couldn't multiplex the audio and video streams.
                // It will offer the same ICE candidates separately for the audio and video announcements.
                OnIceCandidateError?.Invoke(candidate, "Remote ICE candidate has unsupported component.");
            }
            else if (candidate.sdpMLineIndex != 0)
            {
                // This implementation currently only supports audio and video multiplexed on a single channel.
                OnIceCandidateError?.Invoke(candidate, $"Remote ICE candidate only supports multiplexed media, excluding remote candidate with non-zero sdpMLineIndex of {candidate.sdpMLineIndex}.");
            }
            else if (candidate.protocol == RTCIceProtocol.tcp && candidate.tcpType == RTCIceTcpCandidateType.active)
            {
                // Active TCP candidates (RFC 6544) only make outbound connections and advertise the discard
                // port 9 as a placeholder, so there is never anything to connect to. Browsers, e.g. Chrome,
                // send these alongside their UDP candidates. Even with TCP support they could only be paired
                // with a local passive candidate.
                logger.LogDebug("RTP ICE Channel ignoring remote active TCP candidate {Candidate}.", candidate);
                OnIceCandidateError?.Invoke(candidate, $"Remote ICE candidate is an active TCP candidate, which has no listening port that can be connected to.");
            }
            else if (candidate.protocol != RTCIceProtocol.udp)
            {
                // This implementation currently only supports UDP for RTP communications.
                logger.LogDebug("RTP ICE Channel ignoring remote {Protocol} candidate {Candidate}.", candidate.protocol, candidate);
                OnIceCandidateError?.Invoke(candidate, $"Remote ICE candidate has an unsupported transport protocol {candidate.protocol}.");
            }
            else if (IPAddress.TryParse(candidate.address, out var addr) &&
                (IPAddress.Any.Equals(addr) || IPAddress.IPv6Any.Equals(addr)))
            {
                OnIceCandidateError?.Invoke(candidate, $"Remote ICE candidate had a wildcard IP address {candidate.address}.");
            }
            else if (candidate.port <= 0 || candidate.port > IPEndPoint.MaxPort)
            {
                OnIceCandidateError?.Invoke(candidate, $"Remote ICE candidate had an invalid port {candidate.port}.");
            }
            else if(IPAddress.TryParse(candidate.address, out var addrIPv6) &&
                    addrIPv6.AddressFamily == AddressFamily.InterNetworkV6 &&
                    !Socket.OSSupportsIPv6 &&
                    NetServices.HasActiveIPv6Address())
            {
                OnIceCandidateError?.Invoke(candidate, $"Remote ICE candidate was for IPv6 but OS does not support {candidate.address}.");
            }
            else
            {
                // Have a remote candidate. Connectivity checks can start. Note because we support ICE trickle
                // we may also still be gathering candidates. Connectivity checks and gathering can be done in parallel.

                logger.LogDebug("RTP ICE Channel received remote candidate: {candidate}", candidate);

                _remoteCandidates.Add(candidate);

                if (IsBeforeRestartRemoteIceUser(candidate.usernameFragment))
                {
                    // A candidate of the remote peer's ICE generation from before a restart. It's kept
                    // for the source address filter, but not paired (RFC 8445 Section 9).
                    logger.LogDebug("RTP ICE Channel not pairing remote candidate {Candidate}, it's from before the ICE restart.", candidate.ToShortString());

                    lock (_checklistLock)
                    {
                        _previousGenerationRemoteCandidates.Add(candidate);
                    }
                }
                else
                {
                    lock (_checklistLock)
                    {
                        _previousGenerationRemoteCandidates.Remove(candidate);
                    }

                    _pendingRemoteCandidates.Enqueue(candidate);
                }

                RefreshRemoteCandidatesSnapshot();
            }
        }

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
            if (remoteEP == null)
            {
                return false;
            }

            // The source translator (hairpin reconciliation, the same one used when canonicalising
            // peer-reflexive candidates) transforms the observed source, so it has to stay per packet.
            // The candidate-side IPv4-mapped IPv6 normalisation (issue #1603) is precomputed in
            // _knownRemoteEndPoints, so here only the incoming endpoint is normalised, and only when it
            // is itself IPv4-mapped, before a lock-free O(1) lookup.
            var effectiveRemoteEP = RemoteEndpointTranslator?.Invoke(remoteEP) ?? remoteEP;
            var remoteAddr = effectiveRemoteEP.Address.IsIPv4MappedToIPv6
                ? effectiveRemoteEP.Address.MapToIPv4()
                : effectiveRemoteEP.Address;
            var lookupEP = ReferenceEquals(remoteAddr, effectiveRemoteEP.Address)
                ? effectiveRemoteEP
                : new IPEndPoint(remoteAddr, effectiveRemoteEP.Port);

            return _knownRemoteEndPoints.Contains(lookupEP);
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

            // Matched the same way as a binding request (FindChecklistEntryForBindingRequest): on the
            // source as received, or as the hairpin translator maps it.
            var receivedEP = NormaliseIPv4Mapped(remoteEP);
            var canonicalEP = NormaliseIPv4Mapped(RemoteEndpointTranslator?.Invoke(remoteEP) ?? remoteEP);

            lock (_checklistLock)
            {
                foreach (var entry in _checklist)
                {
                    if (entry.State != ChecklistEntryState.Succeeded && entry.BindingRequestsReceived == 0)
                    {
                        continue;
                    }

                    var candidateEP = entry.RemoteCandidate?.DestinationEndPoint;
                    if (candidateEP == null)
                    {
                        continue;
                    }

                    candidateEP = NormaliseIPv4Mapped(candidateEP);
                    if (candidateEP.Equals(receivedEP) || candidateEP.Equals(canonicalEP))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static IPEndPoint NormaliseIPv4Mapped(IPEndPoint endPoint) =>
            endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;

        /// <summary>
        /// Rebuilds the precomputed snapshot of normalised remote candidate endpoints read by
        /// <see cref="IsKnownRemoteEndPoint"/>. Called when a remote candidate is added or its endpoint
        /// is resolved (both rare). IPv4-mapped IPv6 candidate addresses are normalised to pure IPv4
        /// here, once, so the per-packet check does not have to. The lock makes the rebuild and publish
        /// atomic so a concurrent add cannot leave a stale snapshot.
        /// </summary>
        internal void RefreshRemoteCandidatesSnapshot()
        {
            lock (_remoteCandidatesSnapshotLock)
            {
                var endPoints = new HashSet<IPEndPoint>();

                foreach (var candidate in _remoteCandidates)
                {
                    var candidateEP = candidate?.DestinationEndPoint;
                    if (candidateEP == null)
                    {
                        continue;
                    }

                    var candidateAddr = candidateEP.Address.IsIPv4MappedToIPv6
                        ? candidateEP.Address.MapToIPv4()
                        : candidateEP.Address;
                    endPoints.Add(new IPEndPoint(candidateAddr, candidateEP.Port));
                }

                _knownRemoteEndPoints = endPoints;
            }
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
        /// <see cref="RestartIceServers"/>.
        /// </remarks>
        public void Restart()
        {
            // Reset the session state. A callback of these timers may still be running, and stops only its own
            // timer, not the ones StartGathering starts for the restart (see StartTimer).
            StopTimers();

            LocalIceUser = Crypto.GetRandomString(ICE_UFRAG_LENGTH);
            LocalIcePassword = Crypto.GetRandomString(ICE_PASSWORD_LENGTH);
            _localChecklistCandidate.usernameFragment = LocalIceUser;
            _restartAwaitingRemoteCredentials = true;

            _candidates = new ConcurrentBag<RTCIceCandidate>();
            ResetChecklist();
            RestartIceServers();
            IceGatheringState = RTCIceGatheringState.@new;
            IceConnectionState = RTCIceConnectionState.@new;

            StartGathering();
        }

        /// <summary>
        /// Readies the ICE servers to gather the server reflexive and relay candidates of an ICE restart.
        /// The relay candidate from before is the earlier ICE generation's, so the restart's checklist
        /// doesn't pair it, and the restart's is gathered (RFC 8445 Section 9).
        /// </summary>
        /// <remarks>
        /// A TURN allocation is kept, as the pair in use may be relayed by it until the restart nominates
        /// another, and as the server would refuse another Allocate from the same 5-tuple with a 437
        /// (RFC 8656 Section 7.2). A Refresh confirms the server still has it, and its relay and server
        /// reflexive addresses are then the restart's candidates too (RFC 8445 Section 9 and RFC 8839
        /// Section 4.4.1.1.1 allow a restart to reuse candidates). A 437 answer says the server no longer
        /// has it (RFC 8656 Section 8.3), as when it has expired, the server has restarted, or this end's
        /// address has changed, and a new one is allocated. A TURN server whose Allocate is still to be
        /// answered is kept too, and goes on with it, as the allocation it makes would refuse a new one.
        /// Every TURN server is used at once, so each one that hasn't failed is kept like this. The other
        /// ICE servers start afresh: a STUN server's binding is done again, and a server that failed
        /// before is tried again.
        /// </remarks>
        private void RestartIceServers()
        {
            // Waits for a CheckIceServers the disposed timer may still be running.
            lock (_iceServerResolver)
            {
                var turnServers = _iceServerResolver.IceServers.Values
                    .Where(x => x.Error == SocketError.Success && x.IsTurn)
                    .ToList();

                lock (_serverCandidatesLock)
                {
                    _relayChecklistCandidates = new RTCIceCandidate[0];
                }

                _iceServerResolver.InitialiseIceServers(_iceServers, _policy, turnServers);

                foreach (var turnServer in turnServers)
                {
                    turnServer.Gathered = false;

                    if (turnServer.RelayEndPoint != null)
                    {
                        turnServer.StartConfirmingAllocation();
                    }
                }
            }
        }

        /// <summary>
        /// The relay candidate of this ICE generation from a TURN server, or null if it has none yet.
        /// </summary>
        private RTCIceCandidate GetRelayCandidate(IceServer relayServer) =>
            relayServer == null ? null : _relayChecklistCandidates.FirstOrDefault(x => x.IceServer == relayServer);

        /// <summary>
        /// The TURN server a relayed STUN message came through. It's known for one received on this
        /// channel's sockets (see <see cref="t_relayingServer"/>); for one handed to
        /// <see cref="ProcessStunMessage(STUNMessage, IPEndPoint, bool)"/> it's taken to be the first with
        /// a relay candidate or, during an ICE restart before the restart's relay candidates are gathered,
        /// with an allocation, as when only one TURN server is used.
        /// </summary>
        private IceServer GetRelayServer(IceServer relayedBy) =>
            relayedBy ??
            _relayChecklistCandidates.FirstOrDefault()?.IceServer ??
            _iceServerResolver.IceServers.Values.FirstOrDefault(x => x.IsTurn && x.RelayEndPoint != null);

        /// <summary>
        /// The TURN server a packet came from, by the socket it came on and where from, or null if it's
        /// none of them.
        /// </summary>
        private IceServer FindRelayingServer(UdpReceiver receiver, IPEndPoint from)
        {
            if (receiver is IceTcpReceiver)
            {
                var tcpReceivers = m_rtpTcpReceiverByUri;
                var uri = tcpReceivers?.FirstOrDefault(x => x.Value == receiver).Key;
                return uri != null && _iceServerResolver.IceServers.TryGetValue(uri, out var tcpServer) ? tcpServer : null;
            }

            if (from == null)
            {
                return null;
            }

            var address = from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address;
            bool tls = receiver == null;

            return _iceServerResolver.IceServers.Values.FirstOrDefault(x =>
                x.IsTurn &&
                (tls ? x.Uri.Scheme == STUNSchemesEnum.turns : x.IsUdp) &&
                x.ServerEndPoint != null &&
                x.ServerEndPoint.Port == from.Port &&
                (x.ServerEndPoint.Address.IsIPv4MappedToIPv6 ? x.ServerEndPoint.Address.MapToIPv4() : x.ServerEndPoint.Address).Equals(address));
        }

        /// <summary>
        /// Starts the connectivity checks again with a new checklist, for an ICE restart started by
        /// the remote peer alone. The local credentials and candidates are kept.
        /// </summary>
        private void RestartChecks()
        {
            ResetChecklist();
            StartChecksAgain();
        }

        /// <summary>
        /// Runs the connectivity checks for a checklist that has been reset.
        /// </summary>
        private void StartChecksAgain()
        {
            _checklistStartedAt = UtcNow;

            if (IceGatheringState != RTCIceGatheringState.@new && !_closed)
            {
                // Once connected the timer runs at the slower connected check period, and once
                // failed it has been disposed.
                StartTimer(ref _connectivityChecksTimer, DoConnectivityCheck, 0, Ta);
            }

            if (IceConnectionState != RTCIceConnectionState.checking)
            {
                IceConnectionState = RTCIceConnectionState.checking;
                OnIceConnectionStateChange?.Invoke(IceConnectionState);
            }
        }

        /// <summary>
        /// Discards the checklist, any remote candidates still waiting to be added to it, and the
        /// remote peer's end-of-candidates indication, for an ICE restart. The remote candidates known
        /// so far are from before the restart, so the new checklist won't pair them, but they stay
        /// known to the source address filter.
        /// </summary>
        private void ResetChecklist()
        {
            lock (_checklistLock)
            {
                _checklist?.Clear();
                _previousGenerationRemoteCandidates.UnionWith(_remoteCandidates);
                _checklistState = ChecklistState.Running;
                _relayedSuccessAt = DateTime.MinValue;
            }

            while (_pendingRemoteCandidates.TryDequeue(out _)) { }

            _remoteEndOfCandidates = false;
        }

        /// <summary>
        /// Whether the remote peer has indicated end-of-candidates for the current ICE generation
        /// (RFC 8838 Section 14). Candidates it trickles after that are ignored. An ICE restart
        /// clears it.
        /// </summary>
        internal bool RemoteEndOfCandidates => _remoteEndOfCandidates;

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
        internal void SetRemoteEndOfCandidates(string usernameFragment)
        {
            if (usernameFragment != null && RemoteIceUser != null && usernameFragment != RemoteIceUser)
            {
                logger.LogDebug("RTP ICE Channel end-of-candidates indication for username fragment {UsernameFragment} ignored, the remote one is {RemoteIceUser}.",
                    usernameFragment, RemoteIceUser);
                return;
            }

            if (!_remoteEndOfCandidates)
            {
                logger.LogDebug("RTP ICE Channel remote end-of-candidates indication received, later remote candidates will be ignored.");
                _remoteEndOfCandidates = true;
            }
        }

        /// <summary>
        /// Whether a remote username fragment is one the remote peer used before an ICE restart. A
        /// candidate with it belongs to an earlier ICE generation. A username fragment that has not
        /// been seen yet may belong to a remote description still to be set.
        /// </summary>
        internal bool IsPreviousRemoteIceUser(string usernameFragment) =>
            usernameFragment != null && usernameFragment != RemoteIceUser &&
            _previousRemoteIceUsers.ContainsKey(usernameFragment);

        /// <summary>
        /// Whether a remote username fragment is from the remote peer's ICE generation before a restart:
        /// one it used before a restart, or, while a restart of this end waits for the remote peer's new
        /// credentials, the one still in use, which the restart is replacing.
        /// </summary>
        private bool IsBeforeRestartRemoteIceUser(string usernameFragment) =>
            IsPreviousRemoteIceUser(usernameFragment) ||
            (_restartAwaitingRemoteCredentials && usernameFragment != null && usernameFragment == RemoteIceUser);

        /// <summary>
        /// The remote candidates of the current ICE generation, the ones the checklist may pair: all
        /// those known but the ones from before an ICE restart.
        /// </summary>
        private List<RTCIceCandidate> GetGenerationRemoteCandidates()
        {
            lock (_checklistLock)
            {
                return _remoteCandidates.Where(x => !_previousGenerationRemoteCandidates.Contains(x)).ToList();
            }
        }

        /// <summary>
        /// Whether the checklist has still to nominate an entry: before ICE first connects, and
        /// during an ICE restart, when the nominated entry is the one from before the restart.
        /// </summary>
        private bool IsNominationPending =>
            NominatedEntry == null || _checklistState != ChecklistState.Completed;

        /// <summary>
        /// Acquires an ICE candidate for each IP address that this host has except for:
        /// - Loopback addresses must not be included.
        /// - Deprecated IPv4-compatible IPv6 addresses and IPv6 site-local unicast addresses
        ///   must not be included,
        /// - IPv4-mapped IPv6 address should not be included.
        /// - If a non-location tracking IPv6 address is available use it and do not included 
        ///   location tracking enabled IPv6 addresses (i.e. prefer temporary IPv6 addresses over 
        ///   permanent addresses), see RFC6724.
        ///
        /// SECURITY NOTE: https://tools.ietf.org/html/draft-ietf-rtcweb-ip-handling-12#section-5.2
        /// Makes recommendations about how host IP address information should be exposed.
        /// Of particular relevance are:
        /// 
        ///   Mode 1:  Enumerate all addresses: WebRTC MUST use all network
        ///   interfaces to attempt communication with STUN servers, TURN
        ///   servers, or peers.This will converge on the best media
        ///   path, and is ideal when media performance is the highest
        ///   priority, but it discloses the most information.
        ///    
        ///   Mode 2:  Default route + associated local addresses: WebRTC MUST
        ///   follow the kernel routing table rules, which will typically
        ///   cause media packets to take the same route as the
        ///   application's HTTP traffic.  If an enterprise TURN server is
        ///   present, the preferred route MUST be through this TURN
        ///   server.Once an interface has been chosen, the private IPv4
        ///   and IPv6 addresses associated with this interface MUST be
        ///   discovered and provided to the application as host
        ///   candidates.This ensures that direct connections can still
        ///   be established in this mode.
        ///   
        /// This implementation implements Mode 2.
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc8445#section-5.1.1.1
        /// See https://tools.ietf.org/html/rfc6874 for a recommendation on how scope or zone ID's
        /// should be represented as strings in IPv6 link local addresses. Due to parsing
        /// issues in at least two other WebRTC stacks (as of Feb 2021) any zone ID is removed
        /// from an ICE candidate string.
        /// </remarks>
        /// <returns>A list of "host" ICE candidates for the local machine.</returns>
        private List<RTCIceCandidate> GetHostCandidates()
        {
            List<RTCIceCandidate> hostCandidates = new List<RTCIceCandidate>();
            RTCIceCandidateInit init = new RTCIceCandidateInit { usernameFragment = LocalIceUser };

            // RFC8445 states that loopback addresses should not be included in
            // host candidates. If the provided bind address is a loopback
            // address it means no host candidates will be gathered. To avoid this
            // set the desired interface address to the Internet facing address
            // in the event a loopback address was specified.
            //if (_bindAddress != null &&
            //    (IPAddress.IsLoopback(_bindAddress) ||
            //    IPAddress.Any.Equals(_bindAddress) ||
            //    IPAddress.IPv6Any.Equals(_bindAddress)))
            //{
            //    // By setting to null means the default Internet facing interface will be used.
            //    signallingDstAddress = null;
            //}

            var rtpBindAddress = base.RTPLocalEndPoint.Address;

            // We get a list of local addresses that can be used with the address the RTP socket is bound on.
            List<IPAddress> localAddresses = null;
            if (IPAddress.IPv6Any.Equals(rtpBindAddress))
            {
                if (base.RtpSocket.DualMode)
                {
                    // IPv6 dual mode listening on [::] means we can use all valid local addresses.
                    localAddresses = NetServices.GetLocalAddressesOnInterface(_bindAddress, _includeAllInterfaceAddresses)
                        .Where(x => !IPAddress.IsLoopback(x) && !x.IsIPv4MappedToIPv6 && !x.IsIPv6SiteLocal && !x.IsIPv6LinkLocal).ToList();
                }
                else
                {
                    // IPv6 but not dual mode on [::] means can use all valid local IPv6 addresses.
                    localAddresses = NetServices.GetLocalAddressesOnInterface(_bindAddress, _includeAllInterfaceAddresses)
                        .Where(x => x.AddressFamily == AddressFamily.InterNetworkV6
                        && !IPAddress.IsLoopback(x) && !x.IsIPv4MappedToIPv6 && !x.IsIPv6SiteLocal && !x.IsIPv6LinkLocal).ToList();
                }
            }
            else if (IPAddress.Any.Equals(rtpBindAddress))
            {
                // IPv4 on 0.0.0.0 means can use all valid local IPv4 addresses.
                localAddresses = NetServices.GetLocalAddressesOnInterface(_bindAddress, _includeAllInterfaceAddresses)
                    .Where(x => x.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x)).ToList();
            }
            else
            {
                // If not bound on a [::] or 0.0.0.0 means we're only listening on a specific IP address
                // and that's the only one that can be used for the host candidate.
                localAddresses = new List<IPAddress> { rtpBindAddress };
            }

            foreach (var localAddress in localAddresses)
            {
                var hostCandidate = new RTCIceCandidate(init);
                hostCandidate.SetAddressProperties(RTCIceProtocol.udp, localAddress, (ushort)base.RTPPort, RTCIceCandidateType.host, null, 0);

                // We currently only support a single multiplexed connection for all data streams and RTCP.
                if (hostCandidate.component == RTCIceComponent.rtp && hostCandidate.sdpMLineIndex == SDP_MLINE_INDEX)
                {
                    hostCandidates.Add(hostCandidate);

                    OnIceCandidate?.Invoke(hostCandidate);
                }
            }

            return hostCandidates;
        }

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
                // that is later, so the timer goes on.
                var nominatedEntry = NominatedEntry;
                var relayServer = nominatedEntry?.LocalCandidate?.type == RTCIceCandidateType.relay ? nominatedEntry.LocalCandidate.IceServer : null;
                if (relayServer == null)
                {
                    return;
                }
                if (relayServer.TurnTimeToExpiry.Subtract(UtcNow) <= TimeSpan.FromMinutes(1))
                {
                    logger.LogDebug("Sending TURN refresh request to ICE server {Uri}.", relayServer._uri);
                    relayServer.Error = SendTurnRefreshRequest(relayServer);
                }

                // The pair is read once: a renomination while this runs moves NominatedEntry, and
                // the permission and channel are refreshed for the pair the allocation was found for.
                if (nominatedEntry.TurnPermissionsRequestSent >= IceServer.MAX_REQUESTS)
                {
                    logger.LogWarning("ICE RTP channel failed to get a Create Permissions response from {IceServerUri} after {TurnPermissionsRequestSent} attempts.", relayServer._uri, nominatedEntry.TurnPermissionsRequestSent);
                }
                else if (nominatedEntry.TurnPermissionsRequestSent != 1 || nominatedEntry.TurnPermissionsResponseAt == DateTime.MinValue || UtcNow.Subtract(nominatedEntry.TurnPermissionsResponseAt).TotalSeconds >
                         REFRESH_PERMISSION_PERIOD)
                {
                    // Send Create Permissions request to TURN server for remote candidate. It's a new
                    // transaction, so it has a transaction ID of its own (RFC 8489 Section 5), not the ID
                    // of a connectivity check on the pair. The pair keeps the ID with its recent ones, so
                    // that the server's answer is matched to the pair, which records the permission.
                    var transactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
                    nominatedEntry.RequestTransactionID = transactionID;
                    nominatedEntry.TurnPermissionsRequestSent++;
                    logger.LogDebug("ICE RTP channel sending TURN permissions request {TurnPermissionsRequestSent} to server {IceServerUri} for peer {RemoteCandidate} (TxID: {RequestTransactionID}).",
                        nominatedEntry.TurnPermissionsRequestSent, relayServer._uri, nominatedEntry.RemoteCandidate.DestinationEndPoint, transactionID);
                    SendTurnCreatePermissionsRequest(transactionID, relayServer, nominatedEntry.RemoteCandidate.DestinationEndPoint);
                }

                MaintainChannelBinding(nominatedEntry);
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception in {Method}.", nameof(RefreshTurn));
            }
        }

        /// <summary>
        /// Checks the ICE servers, sending the STUN binding and TURN Allocate requests that gather the
        /// server reflexive and relay candidates. Every ICE server is used at once, as RFC 8445 Section
        /// 5.1.1.2 has it: with TURN servers reached over UDP and over TCP, both relay candidates are
        /// gathered, the checks decide between them, and the UDP one, whose priority is higher, is
        /// preferred when both work. Gathering completes when each server has given its candidates or
        /// failed.
        /// </summary>
        /// <param name="own">The timer this callback belongs to.</param>
        private void CheckIceServers(Timer own)
        {
            if (IsReplaced(own, _processIceServersTimer))
            {
                return;
            }

            if (_closed || IceGatheringState == RTCIceGatheringState.complete ||
                !(IceConnectionState == RTCIceConnectionState.@new || IceConnectionState == RTCIceConnectionState.checking))
            {
                logger.LogDebug("ICE RTP channel stopping ICE server checks in gathering state {IceGatheringState} and connection state {IceConnectionState}.", IceGatheringState, IceConnectionState);
                StopIceServerChecks(own);
                return;
            }

            // The lock is to ensure the timer callback doesn't run multiple instances in parallel. 
            if (Monitor.TryEnter(_iceServerResolver))
            {
                try
                {
                    var iceServers = _iceServerResolver.IceServers.Values.ToArray();

                    foreach (var iceServer in iceServers)
                    {
                        if (iceServer.Error == SocketError.Success && !iceServer.Gathered)
                        {
                            CheckIceServer(iceServer);
                        }
                    }

                    if (iceServers.All(x => x.Error != SocketError.Success))
                    {
                        // Every ICE server has failed (unreachable, or refusing the credentials), so there is
                        // nothing left to gather: the gathering process is complete with whatever host
                        // candidates there are, or none if the relay only policy was used. Without this a
                        // caller waiting for gathering to complete (X_WaitForIceGatheringToComplete) would
                        // wait forever whenever host candidates had been gathered.
                        logger.LogDebug("RTP ICE Channel all ICE server connection checks failed, stopping ICE servers timer.");
                        own.Dispose();
                    }

                    CompleteGatheringIfDone();
                }
                finally
                {
                    Monitor.Exit(_iceServerResolver);
                }
            }
        }

        /// <summary>
        /// Stops the ICE server checks once gathering is over, and starts refreshing the TURN allocation in use.
        /// The callback that decided to stop may have found gathering over before an ICE restart that has since
        /// started the restart's own checks: then it stops only its own timer, and the restart's checks go on.
        /// Checking that its timer is still the channel's, and starting the refresh, are one step under
        /// <see cref="_timersLock"/>, which the restart holds too to replace the timers.
        /// </summary>
        /// <param name="own">The ICE server checks timer of the callback that stops them.</param>
        internal void StopIceServerChecks(Timer own)
        {
            lock (_timersLock)
            {
                own.Dispose();

                if (own == _processIceServersTimer && !_closed)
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
        /// Runs the state machine of one ICE server, still gathering: it sends the request due, or
        /// fails the server if it can't be reached or refuses the credentials.
        /// </summary>
        private void CheckIceServer(IceServer iceServer)
        {
            if (!iceServer.ConfirmingAllocation &&
                ((iceServer.IsTurn && iceServer.RelayEndPoint != null) ||
                (!iceServer.IsTurn && iceServer.ServerReflexiveEndPoint != null)))
            {
                // Successfully set up the ICE server; its candidates are being added. Do nothing.
            }
            // If the ICE server hasn't yet been resolved skip and retry again when the next ICE server check runs.
            else if (iceServer.ServerEndPoint == null &&
                UtcNow.Subtract(iceServer.DnsLookupSentAt).TotalSeconds < IceServer.DNS_LOOKUP_TIMEOUT_SECONDS)
            {
                // Do nothing.
            }
            // DNS lookup for ICE server host has timed out.
            else if (iceServer.ServerEndPoint == null)
            {
                logger.LogWarning("ICE server DNS resolution failed for {Uri}.", iceServer._uri);
                iceServer.Error = SocketError.TimedOut;
            }
            // Maximum number of requests have been sent to the ICE server without a response: since its last
            // response, as a server that has answered, such as with a 401 asking for credentials, can still go
            // quiet.
            else if (iceServer.OutstandingRequestsSent >= IceServer.MAX_REQUESTS)
            {
                logger.LogWarning("Connection attempt to ICE server {Uri} timed out after {RequestsSent} requests.", iceServer._uri, iceServer.OutstandingRequestsSent);
                iceServer.Error = SocketError.TimedOut;
            }
            // Maximum number of error response have been received for the requests sent to this ICE server.
            else if (iceServer.ErrorResponseCount >= IceServer.MAX_ERRORS)
            {
                logger.LogWarning("Connection attempt to ICE server {Uri} cancelled after {ErrorResponseCount} error responses.", iceServer._uri, iceServer.ErrorResponseCount);
                iceServer.Error = SocketError.AccessDenied;
            }
            // Confirm the TURN allocation an ICE restart keeps.
            else if (iceServer.ConfirmingAllocation)
            {
                logger.LogDebug("Sending TURN refresh request to ICE server {Uri} to confirm its allocation for an ICE restart.", iceServer._uri);
                iceServer.Error = SendTurnRefreshRequest(iceServer);
            }
            // Send STUN binding request.
            else if (iceServer.ServerReflexiveEndPoint == null && !iceServer.IsTurn)
            {
                logger.LogDebug("Sending STUN binding request to ICE server {Uri} with address {EndPoint}.", iceServer._uri, iceServer.ServerEndPoint);
                iceServer.Error = SendStunBindingRequest(iceServer);
            }
            // Send TURN binding request.
            else if (iceServer.ServerReflexiveEndPoint == null && iceServer.IsTurn)
            {
                logger.LogDebug("Sending TURN allocate request to ICE server {Uri} with address {EndPoint}.", iceServer._uri, iceServer.ServerEndPoint);
                iceServer.Error = SendTurnAllocateRequest(iceServer);
            }
            else
            {
                logger.LogWarning("The ICE server reached an unexpected state {Uri}.", iceServer._uri);
            }
        }

        /// <summary>
        /// Completes gathering once every ICE server has given its candidates or failed.
        /// </summary>
        private void CompleteGatheringIfDone()
        {
            if (IceGatheringState != RTCIceGatheringState.gathering ||
                !_iceServerResolver.IceServers.Values.All(x => x.Gathered || x.Error != SocketError.Success))
            {
                return;
            }

            lock (_serverCandidatesLock)
            {
                if (IceGatheringState != RTCIceGatheringState.gathering)
                {
                    return;
                }

                IceGatheringState = RTCIceGatheringState.complete;
            }

            OnIceGatheringStateChange?.Invoke(RTCIceGatheringState.complete);
        }

        /// <summary>
        /// Adds candidates and updates the checklist for an ICE server that has completed
        /// the initial connectivity checks.
        /// </summary>
        /// <param name="iceServer">The ICE server that the initial checks have been completed
        /// for.</param>
        private async Task AddCandidatesForIceServer(IceServer iceServer)
        {
            RTCIceCandidateInit init = new RTCIceCandidateInit
            {
                usernameFragment = LocalIceUser,
                sdpMid = SDP_MID,
                sdpMLineIndex = SDP_MLINE_INDEX,
            };

            // Done with until an ICE restart, so its checks stop.
            iceServer.Gathered = true;

            // Only from a server reached over UDP: one learnt over TCP or TLS is the NAT's mapping for
            // that connection, of no use to UDP media. One already gathered from another server is
            // redundant (RFC 8445 Section 5.1.3).
            RTCIceCandidate svrRflxCandidate = null;
            if (_policy == RTCIceTransportPolicy.all && iceServer.ServerReflexiveEndPoint != null && iceServer.IsUdp)
            {
                lock (_serverCandidatesLock)
                {
                    var srflxEndPoint = iceServer.ServerReflexiveEndPoint;
                    if (!_candidates.Any(x => x.type == RTCIceCandidateType.srflx && x.usernameFragment == LocalIceUser &&
                        x.address == srflxEndPoint.Address.ToString() && x.port == srflxEndPoint.Port))
                    {
                        svrRflxCandidate = iceServer.GetCandidate(init, RTCIceCandidateType.srflx);
                        if (svrRflxCandidate != null)
                        {
                            _candidates.Add(svrRflxCandidate);
                        }
                    }
                }
            }

            if (svrRflxCandidate != null)
            {
                logger.LogDebug("Adding server reflex ICE candidate for ICE server {Uri} and {EndPoint}.", iceServer._uri, iceServer.ServerReflexiveEndPoint);

                // Note server reflexive candidates don't update the checklist pairs since it's merely an
                // alternative way to represent an existing host candidate.
                OnIceCandidate?.Invoke(svrRflxCandidate);
            }

            if (iceServer.RelayEndPoint != null)
            {
                RTCIceCandidate relayCandidate = iceServer.GetCandidate(init, RTCIceCandidateType.relay);
                bool added = false;

                if (relayCandidate != null)
                {
                    relayCandidate.SetDestinationEndPoint(iceServer.RelayEndPoint);

                    // A local relay candidate is stored so it can be paired with any remote candidates
                    // that arrive after the checklist update carried out in this method. One per server.
                    lock (_serverCandidatesLock)
                    {
                        var relayCandidates = _relayChecklistCandidates;
                        if (!relayCandidates.Any(x => x.IceServer == iceServer))
                        {
                            _relayChecklistCandidates = relayCandidates.Concat(new[] { relayCandidate }).ToArray();
                            _candidates.Add(relayCandidate);
                            added = true;
                        }
                    }
                }

                if (added)
                {
                    logger.LogDebug("Adding relay ICE candidate for ICE server {Uri} and {EndPoint}.", iceServer._uri, iceServer.RelayEndPoint);
                    OnIceCandidate?.Invoke(relayCandidate);

                    foreach (var remoteCandidate in GetGenerationRemoteCandidates())
                    {
                        await UpdateChecklist(relayCandidate, remoteCandidate).ConfigureAwait(false);
                    }
                }
            }

            CompleteGatheringIfDone();
        }

        /// <summary>
        /// Updates the checklist with new candidate pairs.
        /// </summary>
        /// <remarks>
        /// From https://tools.ietf.org/html/rfc8445#section-6.1.2.2:
        /// IPv6 link-local addresses MUST NOT be paired with other than link-local addresses.
        /// </remarks>
        /// <param name="localCandidate">The local candidate for the checklist entry.</param>
        /// <param name="remoteCandidate">The remote candidate to attempt to create a new checklist
        /// entry for.</param>
        internal async Task UpdateChecklist(RTCIceCandidate localCandidate, RTCIceCandidate remoteCandidate)
        {
            if (localCandidate == null)
            {
                logger.LogError("{Method} the local candidate supplied to UpdateChecklist was null.", nameof(UpdateChecklist));
                return;
            }
            else if (remoteCandidate == null)
            {
                logger.LogError("{Method} the remote candidate supplied to UpdateChecklist was null.", nameof(UpdateChecklist));
                return;
            }

            // Counted from before the first await, so a candidate taken off the pending queue is always
            // either still queued or counted here while the checklist decides whether it has failed.
            Interlocked.Increment(ref _remoteCandidatesBeingPaired);

            // This method is called in a fire and forget fashion so any exceptions need to be handled here.
            try
            {
                // Attempt to resolve the remote candidate address.
                if (!IPAddress.TryParse(remoteCandidate.address, out var remoteCandidateIPAddr))
                {
                    if (remoteCandidate.address.EndsWith(MDNS_TLD, StringComparison.OrdinalIgnoreCase))
                    {
                        var addresses = await ResolveMdnsName(remoteCandidate).ConfigureAwait(false);
                        if (addresses.Length == 0)
                        {
                            logger.LogWarning("RTP ICE channel MDNS resolver failed to resolve {RemoteCandidateAddress}.", remoteCandidate.address);
                        }
                        else
                        {
                            remoteCandidateIPAddr = addresses[0];
                            logger.LogDebug("RTP ICE channel resolved MDNS hostname {RemoteCandidateAddress} to {RemoteCandidateIPAddr}.", remoteCandidate.address, remoteCandidateIPAddr);

                            var remoteEP = new IPEndPoint(remoteCandidateIPAddr, remoteCandidate.port);
                            remoteCandidate.SetDestinationEndPoint(remoteEP);
                        }
                    }
                    else
                    {
                        // The candidate string can be a hostname or an IP address.
                        var lookupResult = await _dnsLookupClient.QueryAsync(remoteCandidate.address, DnsClient.QueryType.A).ConfigureAwait(false);

                        if (lookupResult.Answers.Count > 0)
                        {
                            remoteCandidateIPAddr = lookupResult.Answers.AddressRecords().FirstOrDefault()?.Address;
                            logger.LogWarning("RTP ICE channel resolved remote candidate {RemoteCandidateAddress} to {RemoteCandidateIPAddr}.", remoteCandidate.address, remoteCandidateIPAddr);
                        }
                        else
                        {
                            logger.LogDebug("RTP ICE channel failed to resolve remote candidate {RemoteCandidateAddress}.", remoteCandidate.address);
                        }

                        if (remoteCandidateIPAddr != null)
                        {
                            var remoteEP = new IPEndPoint(remoteCandidateIPAddr, remoteCandidate.port);
                            remoteCandidate.SetDestinationEndPoint(remoteEP);
                        }
                    }
                }
                else
                {
                    var remoteEP = new IPEndPoint(remoteCandidateIPAddr, remoteCandidate.port);
                    remoteCandidate.SetDestinationEndPoint(remoteEP);
                }

                // If the remote candidate is resolvable create a new checklist entry.
                if (remoteCandidate.DestinationEndPoint != null)
                {
                    // The endpoint may have just been resolved (DNS / mDNS), so refresh the precomputed
                    // snapshot the source filter reads against.
                    RefreshRemoteCandidatesSnapshot();

                    bool supportsIPv4 = true;
                    bool supportsIPv6 = false;

                    if (localCandidate.type == RTCIceCandidateType.relay)
                    {
                        supportsIPv4 = localCandidate.DestinationEndPoint.AddressFamily == AddressFamily.InterNetwork;
                        supportsIPv6 = localCandidate.DestinationEndPoint.AddressFamily == AddressFamily.InterNetworkV6;
                    }
                    else
                    {
                        supportsIPv4 = base.RtpSocket.AddressFamily == AddressFamily.InterNetwork || base.IsDualMode;
                        supportsIPv6 = base.RtpSocket.AddressFamily == AddressFamily.InterNetworkV6 || base.IsDualMode;

                        if (supportsIPv6 &&
                            remoteCandidateIPAddr.AddressFamily == AddressFamily.InterNetworkV6 &&
                            !remoteCandidateIPAddr.IsIPv4MappedToIPv6 &&
                            !HasRouteToIPv6(remoteCandidateIPAddr))
                        {
                            // An IPv6 socket alone doesn't mean the remote IPv6 address can be reached. Without a route
                            // every check on the pair fails with a network unreachable error, so don't create it.
                            logger.LogDebug("RTP ICE Channel not pairing remote candidate {RemoteCandidate}, no route to its IPv6 address.", remoteCandidate.ToShortString());
                            supportsIPv6 = false;
                        }
                    }

                    lock (_checklistLock)
                    {
                        if (_previousGenerationRemoteCandidates.Contains(remoteCandidate))
                        {
                            // An ICE restart came while the candidate's name was being resolved. It's from the
                            // ICE generation before the restart, so it isn't paired (RFC 8445 Section 9).
                            logger.LogDebug("RTP ICE Channel not pairing remote candidate {RemoteCandidate}, it's from before an ICE restart.", remoteCandidate.ToShortString());
                        }
                        else if (remoteCandidateIPAddr.AddressFamily == AddressFamily.InterNetwork && supportsIPv4 ||
                            remoteCandidateIPAddr.AddressFamily == AddressFamily.InterNetworkV6 && supportsIPv6)
                        {
                            ChecklistEntry entry = new ChecklistEntry(localCandidate, remoteCandidate, IsController) { Clock = _readClock };

                            // Because only ONE checklist is currently supported each candidate pair can be set to
                            // a "waiting" state. If an additional checklist is ever added then only one candidate
                            // pair with the same foundation should be set to waiting across all checklists.
                            // See https://tools.ietf.org/html/rfc8445#section-6.1.2.6 for a somewhat convoluted
                            // explanation and example.
                            entry.State = ChecklistEntryState.Waiting;

                            AddChecklistEntry(entry);
                        }

                        // Finally sort the checklist to put it in priority order and if necessary remove lower 
                        // priority pairs.
                        _checklist.Sort();

                        while (_checklist.Count > MAX_CHECKLIST_ENTRIES)
                        {
                            _checklist.RemoveAt(_checklist.Count - 1);
                        }
                    }
                }
                else
                {
                    logger.LogWarning("RTP ICE Channel could not create a check list entry for a remote candidate with no destination end point, {RemoteCandidate}.", remoteCandidate);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception in {Method}.", nameof(UpdateChecklist));
            }
            finally
            {
                Interlocked.Decrement(ref _remoteCandidatesBeingPaired);
            }
        }

        /// <summary>
        /// Attempts to add a checklist entry. If there is already an equivalent entry in the checklist
        /// the entry may not be added or may replace an existing entry.
        /// </summary>
        /// <param name="entry">The new entry to attempt to add to the checklist.</param>
        private void AddChecklistEntry(ChecklistEntry entry)
        {
            // Check if there is already an entry that matches the remote candidate.
            // Note: The implementation in this class relies binding the socket used for all
            // local candidates on a SINGLE address (typically 0.0.0.0 or [::]). Consequently
            // there is no need to check the local candidate when determining duplicates. As long
            // as there is one checklist entry with each remote candidate the connectivity check will
            // work. To put it another way the local candidate information is not used on the 
            // "Nominated" pair.
            //
            // A relay candidate is the exception: it is its own base (RFC 8445 Section 5.1.1.2), so
            // pairs of the same remote candidate with the relay candidates of different TURN servers
            // aren't redundant (RFC 8445 Section 6.1.2.4). Each is kept and checked, so that a relay
            // reached over UDP and one reached over TCP can both be tried.

            var entryRemoteEP = entry.RemoteCandidate.DestinationEndPoint;

            lock (_checklistLock)
            {
                var existingEntry = _checklist.Where(x =>
                    x.LocalCandidate.type == entry.LocalCandidate.type
                    && (entry.LocalCandidate.type != RTCIceCandidateType.relay || x.LocalCandidate.IceServer == entry.LocalCandidate.IceServer)
                    && x.RemoteCandidate.DestinationEndPoint != null
                    && x.RemoteCandidate.DestinationEndPoint.Address.Equals(entryRemoteEP.Address)
                    && x.RemoteCandidate.DestinationEndPoint.Port == entryRemoteEP.Port
                    && x.RemoteCandidate.protocol == entry.RemoteCandidate.protocol).SingleOrDefault();

                if (existingEntry != null)
                {
                    // Don't replace an existing checklist entry if it's already acting as the nominated entry.
                    if (!existingEntry.Nominated)
                    {
                        if (entry.Priority > existingEntry.Priority)
                        {
                            logger.LogDebug("Removing lower priority entry and adding candidate pair to checklist for: {RemoteCandidate}", entry.RemoteCandidate);
                            _checklist.Remove(existingEntry);
                            _checklist.Add(entry);
                        }
                        else
                        {
                            logger.LogDebug("Existing checklist entry has higher priority, NOT adding entry for: {RemoteCandidate}", entry.RemoteCandidate);
                        }
                    }
                }
                else
                {
                    // No existing entry.
                    logger.LogDebug("Adding new candidate pair to checklist for: {LocalCandidate}->{RemoteCandidate}", entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());
                    _checklist.Add(entry);
                }
            }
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

            switch (IceConnectionState)
            {
                case RTCIceConnectionState.@new:
                case RTCIceConnectionState.checking:
                    ProcessChecklist();
                    break;

                case RTCIceConnectionState.connected:
                case RTCIceConnectionState.disconnected:
                    // Periodic checks on the nominated peer.
                    SendCheckOnConnectedPair(NominatedEntry, own);
                    break;

                case RTCIceConnectionState.failed:
                case RTCIceConnectionState.closed:
                    logger.LogDebug("ICE RTP channel stopping connectivity checks in connection state {IceConnectionState}.", IceConnectionState);
                    own.Dispose();
                    break;
            }
        }

        /// <summary>
        /// Processes the checklist and sends any required STUN requests to perform connectivity checks.
        /// </summary>
        /// <remarks>
        /// The scheduling mechanism for ICE is specified in https://tools.ietf.org/html/rfc8445#section-6.1.4.
        /// </remarks>
        private async void ProcessChecklist()
        {
            if (!_closed && (IceConnectionState == RTCIceConnectionState.@new ||
                IceConnectionState == RTCIceConnectionState.checking))
            {
                while (_pendingRemoteCandidates.Count() > 0)
                {
                    if (_pendingRemoteCandidates.TryDequeue(out var candidate))
                    {
                        if (_policy != RTCIceTransportPolicy.relay)
                        {
                            // The reason not to wait for this operation is that the ICE candidate can
                            // contain a hostname and require a DNS lookup. There's nothing that can be done
                            // if the DNS lookup fails so initiate the task and then keep going with
                            // adding any other pending candidates and move on with processing the check list.
                            _ = UpdateChecklist(_localChecklistCandidate, candidate);
                        }

                        // A checklist entry for each relay candidate as well.
                        foreach (var relayChecklistCandidate in _relayChecklistCandidates)
                        {
                            // The local relay candidate has already been checked and any hostnames 
                            // resolved when the ICE servers were checked.
                            await UpdateChecklist(relayChecklistCandidate, candidate).ConfigureAwait(false);
                        }
                    }
                }

                // The connection state will be set to checking when the remote ICE user and password are available.
                // Until that happens there is no work to do.
                if (IceConnectionState == RTCIceConnectionState.checking)
                {
                    lock (_checklistLock)
                    {
                        if (_checklist.Count > 0)
                        {
                            if (RemoteIceUser == null || RemoteIcePassword == null)
                            {
                                logger.LogWarning("ICE RTP channel checklist processing cannot occur as either the remote ICE user or password are not set.");
                                IceConnectionState = RTCIceConnectionState.failed;
                            }
                            else
                            {
                                // The checklist gets sorted into priority order whenever a remote candidate and its corresponding candidate pairs
                                // are added. At this point it can be relied upon that the checklist is correctly sorted by candidate pair priority.

                                // Do a check for any timed out entries.
                                var failedEntries = _checklist.Where(x => x.State == ChecklistEntryState.InProgress
                                       && UtcNow.Subtract(x.FirstCheckSentAt).TotalSeconds > FAILED_TIMEOUT_PERIOD).ToList();

                                foreach (var failedEntry in failedEntries)
                                {
                                    logger.LogDebug("ICE RTP channel checks for checklist entry have timed out, state being set to failed: {LocalCandidate}->{RemoteCandidate}.", failedEntry.LocalCandidate.ToShortString(), failedEntry.RemoteCandidate.ToShortString());
                                    failedEntry.State = ChecklistEntryState.Failed;
                                }

                                if (IsController && IsNominationPending && _relayedSuccessAt != DateTime.MinValue)
                                {
                                    // A relayed pair's nomination is being held for a better one (WaitForBetterRelayedPair):
                                    // nominate the best that has succeeded once the better ones have failed or the wait is over.
                                    ProcessNominateLogicAsController(null);
                                }

                                // Move on to checking for  checklist entries that need an initial check sent.
                                var nextEntry = _checklist.Where(x => x.State == ChecklistEntryState.Waiting).FirstOrDefault();

                                if (nextEntry != null)
                                {
                                    SendConnectivityCheck(nextEntry, false);
                                    return;
                                }

                                var rto = RTO;
                                // No waiting entries so check for ones requiring a retransmit.
                                var retransmitEntry = _checklist.FirstOrDefault(x => x.State == ChecklistEntryState.InProgress
                                    && UtcNow.Subtract(x.LastCheckSentAt).TotalMilliseconds > rto);

                                if (retransmitEntry != null)
                                {
                                    SendConnectivityCheck(retransmitEntry, false);
                                    return;
                                }

                                if (IceGatheringState == RTCIceGatheringState.complete)
                                {
                                    //Try force finalize process as probably we lost any RtpPacketResponse during process and we are unable to finalize process
                                    if (IsNominationPending)
                                    {
                                        // Do a check for any timed out that has succeded
                                        var failedNominatedEntries = _checklist.Where(x =>
                                            x.State == ChecklistEntryState.Succeeded
                                            && x.LastCheckSentAt > System.DateTime.MinValue
                                            && UtcNow.Subtract(x.LastCheckSentAt).TotalSeconds > FAILED_TIMEOUT_PERIOD).ToList();

                                        var requireReprocess = false;
                                        foreach (var failedNominatedEntry in failedNominatedEntries)
                                        {
                                            //Recalculate logic when we lost a nominated entry
                                            if (failedNominatedEntry.Nominated)
                                            {
                                                requireReprocess = true;
                                            }

                                            failedNominatedEntry.State = ChecklistEntryState.Failed;
                                            failedNominatedEntry.Nominated = false;

                                            logger.LogDebug("ICE RTP channel checks for succeded checklist entry have timed out, state being set to failed: {LocalCandidate}->{RemoteCandidate}.", failedNominatedEntry.LocalCandidate.ToShortString(), failedNominatedEntry.RemoteCandidate.ToShortString());
                                        }

                                        //Try nominate another entry
                                        if (requireReprocess)
                                        {
                                            ProcessNominateLogicAsController(null);
                                        }
                                    }

                                    // If this point is reached and all entries are in a failed state then the overall result
                                    // of the ICE check is a failure, once no more candidates are to come (RFC 8838 Section 8).
                                    if (_checklist.All(x => x.State == ChecklistEntryState.Failed))
                                    {
                                        if (AreRemoteCandidatesComplete)
                                        {
                                            logger.LogDebug("ICE RTP channel connect failed as all checklist entries are in a failed state.");
                                            FailChecklist();
                                        }
                                        else if (HasChecklistTimedOut)
                                        {
                                            logger.LogDebug("ICE RTP channel connect failed as all checklist entries are in a failed state, and the remote peer sent no end-of-candidates indication within {FailedTimeout}s.",
                                                FAILED_TIMEOUT_PERIOD);
                                            FailChecklist();
                                        }
                                    }
                                }
                            }
                        }
                        else if (HasChecklistTimedOut)
                        {
                            // No checklist entries were made available before the failed timeout.
                            logger.LogWarning("ICE RTP channel failed to connect as no checklist entries became available within {ElapsedSeconds}s.", UtcNow.Subtract(_checklistStartedAt).TotalSeconds);

                            // No point going to an ICE disconnected state as there was never a connection and therefore
                            // nothing to monitor for a re-connection.
                            FailChecklist();
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Whether the remote peer has no more candidates to give for the checklist: it has sent its
        /// end-of-candidates indication, and the ones it gave have all been paired, none waiting on an
        /// mDNS or DNS lookup. Until then a Trickle ICE agent keeps a checklist whose entries have all
        /// failed running (RFC 8838 Section 8).
        /// </summary>
        private bool AreRemoteCandidatesComplete =>
            _remoteEndOfCandidates &&
            _pendingRemoteCandidates.IsEmpty &&
            Volatile.Read(ref _remoteCandidatesBeingPaired) == 0;

        /// <summary>
        /// Whether the checks have run for <see cref="FAILED_TIMEOUT_PERIOD"/>, after which the checklist
        /// fails without a connection, end-of-candidates indication or not.
        /// </summary>
        private bool HasChecklistTimedOut =>
            _checklistStartedAt != DateTime.MinValue &&
            UtcNow.Subtract(_checklistStartedAt).TotalSeconds > FAILED_TIMEOUT_PERIOD;

        /// <summary>
        /// Sets the checklist and the connection failed. The caller holds <see cref="_checklistLock"/>.
        /// </summary>
        private void FailChecklist()
        {
            _checklistState = ChecklistState.Failed;
            IceConnectionState = RTCIceConnectionState.failed;
            OnIceConnectionStateChange?.Invoke(IceConnectionState);
        }

        /// <summary>
        /// Sets the nominated checklist entry. This action completes the checklist processing and 
        /// indicates the connection checks were successful.
        /// </summary>
        /// <param name="entry">The checklist entry that was nominated.</param>
        private void SetNominatedEntry(ChecklistEntry entry)
        {
            if (IsNominationPending)
            {
                _connectedAt = UtcNow;
                int duration = (int)_connectedAt.Subtract(_startedGatheringAt).TotalMilliseconds;

                if (NominatedEntry == null)
                {
                    logger.LogDebug("ICE RTP channel connected after {Duration:0.##}ms {LocalCandidate}->{RemoteCandidate}.", duration, entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());
                }
                else
                {
                    logger.LogDebug("ICE RTP channel restart connected {LocalCandidate}->{RemoteCandidate}, previously {PreviousRemoteCandidate}.", entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString(), NominatedEntry.RemoteCandidate.ToShortString());
                }

                entry.Nominated = true;
                entry.LastConnectedResponseAt = UtcNow;
                _checklistState = ChecklistState.Completed;
                _connectivityChecksTimer.Change(CONNECTED_CHECK_PERIOD * 1000, CONNECTED_CHECK_PERIOD * 1000);
                NominatedEntry = entry;
                IceConnectionState = RTCIceConnectionState.connected;
                OnIceConnectionStateChange?.Invoke(RTCIceConnectionState.connected);
            }
            else
            {
                // The nominated entry has been changed.
                logger.LogDebug("ICE RTP channel remote nominated candidate changed from {OldCandidate} to {NewCandidate}.", NominatedEntry.RemoteCandidate.ToShortString(), entry.RemoteCandidate.ToShortString());

                entry.Nominated = true;
                entry.LastConnectedResponseAt = UtcNow;
                NominatedEntry = entry;
                OnIceConnectionStateChange?.Invoke(RTCIceConnectionState.connected);
            }
        }

        /// <summary>
        /// Once connected, moves the nominated entry to the highest priority entry the remote peer
        /// has nominated and our own check has verified, if that is better than the one in use.
        /// The entry in use is kept while it is verified and no verified nomination outranks it.
        /// </summary>
        private void SelectRemoteNominatedEntry()
        {
            ChecklistEntry best;

            lock (_checklistLock)
            {
                best = _checklist
                    .Where(x => x.RemoteNominated && IsFresh(x) && IsStillAnswering(x))
                    .OrderByDescending(x => x.Priority)
                    .FirstOrDefault();
            }

            var current = NominatedEntry;

            if (best == null || current == null ||
                best.RemoteCandidate.ToString() == current.RemoteCandidate.ToString() ||
                (IsStillAnswering(current) && best.Priority <= current.Priority))
            {
                return;
            }

            logger.LogDebug("ICE RTP channel remote peer nominated a new candidate: {RemoteCandidate}.", best.RemoteCandidate.ToShortString());
            SetNominatedEntry(best);
        }

        /// <summary>
        /// Whether the entry has not stopped answering our checks: none is unanswered,
        /// or the first unanswered one is still within its grace. An entry nobody has checked yet
        /// keeps its benefit of the doubt; one that answered and has since died loses it
        /// <see cref="RENOMINATION_CHECK_GRACE_MS"/> after the first check it leaves unanswered.
        /// One that has never answered loses it sooner, <see cref="RENOMINATION_FIRST_CHECK_GRACE_MS"/>:
        /// the first nomination is taken unchecked, and a dead one held for the full grace delays
        /// DTLS by a retransmit (2.5 s, measured with Chrome on the Android emulator).
        /// </summary>
        private bool IsStillAnswering(ChecklistEntry entry) =>
            entry.UnansweredSince == DateTime.MinValue ||
            entry.LastResponseAt >= entry.UnansweredSince ||
            UtcNow.Subtract(entry.UnansweredSince).TotalMilliseconds <
                (entry.LastResponseAt == DateTime.MinValue ? RENOMINATION_FIRST_CHECK_GRACE_MS : RENOMINATION_CHECK_GRACE_MS);

        /// <summary>
        /// Whether a candidate answered a check of ours recently enough to move to. One that
        /// answered once and has not been checked since may have died meanwhile: a phone's
        /// mobile-data path, verified before it went back to Wi-Fi and turned mobile data off,
        /// was moved to again and swallowed 5 s of audio, measured with Chrome on the Android
        /// emulator. An entry the peer is nominating is checked on each nomination, so stays fresh.
        /// </summary>
        private bool IsFresh(ChecklistEntry entry) =>
            entry.LastResponseAt != DateTime.MinValue &&
            UtcNow.Subtract(entry.LastResponseAt).TotalMilliseconds < RENOMINATION_FRESH_MS;

        /// <summary>
        /// Checks an entry that takes part in a renomination, at most every
        /// <see cref="RENOMINATION_CHECK_INTERVAL_MS"/>.
        /// </summary>
        private void RecheckForRenomination(ChecklistEntry entry)
        {
            if (UtcNow.Subtract(entry.LastCheckSentAt).TotalMilliseconds < RENOMINATION_CHECK_INTERVAL_MS)
            {
                return;
            }

            logger.LogDebug("ICE RTP channel checking candidate for a renomination: {RemoteCandidate}.", entry.RemoteCandidate.ToShortString());
            SendConnectivityCheck(entry, false);
        }

        /// <summary>
        /// Performs a connectivity check for a single candidate pair entry.
        /// </summary>
        /// <param name="candidatePair">The candidate pair to perform a connectivity check for.</param>
        /// <param name="setUseCandidate">If true indicates we are acting as the "controlling" ICE agent
        /// and are nominating this candidate as the chosen one.</param>
        /// <remarks>As specified in https://tools.ietf.org/html/rfc8445#section-7.2.4.
        /// 
        /// Relay candidates are a special (and more difficult) case. The extra steps required to send packets via
        /// a TURN server are:
        /// - A Channel Bind request needs to be sent for each peer end point the channel will be used to
        ///   communicate with.
        /// - Packets need to be sent and received as TURN Channel Data messages.
        /// </remarks>
        /// 
        private void SendConnectivityCheck(ChecklistEntry candidatePair, bool setUseCandidate)
        {
            if (_closed)
            {
                return;
            }

            if (candidatePair.FirstCheckSentAt == DateTime.MinValue)
            {
                candidatePair.FirstCheckSentAt = UtcNow;
                candidatePair.State = ChecklistEntryState.InProgress;
            }

            candidatePair.MarkCheckSent();
            candidatePair.ChecksSent++;
            candidatePair.RequestTransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);

            bool isRelayCheck = candidatePair.LocalCandidate.type == RTCIceCandidateType.relay;
            //bool isTcpProtocol = candidatePair.LocalCandidate.IceServer?.Protocol == ProtocolType.Tcp;

            if (isRelayCheck && candidatePair.TurnPermissionsResponseAt == DateTime.MinValue)
            {
                if (candidatePair.TurnPermissionsRequestSent >= IceServer.MAX_REQUESTS)
                {
                    logger.LogWarning("ICE RTP channel failed to get a Create Permissions response from {IceServerUri} after {TurnPermissionsRequestSent} attempts.", candidatePair.LocalCandidate.IceServer._uri, candidatePair.TurnPermissionsRequestSent);
                    candidatePair.State = ChecklistEntryState.Failed;
                }
                else
                {
                    // Send Create Permissions request to TURN server for remote candidate.
                    candidatePair.TurnPermissionsRequestSent++;

                    logger.LogDebug("ICE RTP channel sending TURN permissions request {TurnPermissionsRequestSent} to server {IceServerUri} for peer {RemoteCandidate} (TxID: {RequestTransactionID}).", candidatePair.TurnPermissionsRequestSent, candidatePair.LocalCandidate.IceServer._uri, candidatePair.RemoteCandidate.DestinationEndPoint, candidatePair.RequestTransactionID);
                    SendTurnCreatePermissionsRequest(candidatePair.RequestTransactionID, candidatePair.LocalCandidate.IceServer, candidatePair.RemoteCandidate.DestinationEndPoint);
                }
            }
            else
            {
                if (candidatePair.LocalCandidate.type == RTCIceCandidateType.relay)
                {
                    IPEndPoint relayServerEP = candidatePair.LocalCandidate.IceServer.ServerEndPoint;
                    logger.LogDebug("ICE RTP channel sending connectivity check for {LocalCandidate}->{RemoteCandidate} from {LocalEndPoint} to relay at {RelayServerEndPoint} (use candidate {SetUseCandidate}).", candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString(), base.RTPLocalEndPoint, relayServerEP, setUseCandidate);
                }
                else
                {
                    IPEndPoint remoteEndPoint = candidatePair.RemoteCandidate.DestinationEndPoint;
                    logger.LogDebug("ICE RTP channel sending connectivity check for {LocalCandidate}->{RemoteCandidate} from {LocalEndPoint} to {RemoteEndPoint} (use candidate {SetUseCandidate}).", candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString(), base.RTPLocalEndPoint, remoteEndPoint, setUseCandidate);
                }
                SendSTUNBindingRequest(candidatePair, setUseCandidate);
            }
        }

        /// <summary>
        /// Builds and sends a STUN binding request to a remote peer based on the candidate pair properties.
        /// </summary>
        /// <param name="candidatePair">The candidate pair identifying the remote peer to send the STUN Binding Request
        /// to.</param>
        /// <param name="setUseCandidate">Set to true to add a "UseCandidate" attribute to the STUN request.</param>
        private void SendSTUNBindingRequest(ChecklistEntry candidatePair, bool setUseCandidate)
        {
            candidatePair.MarkBindingCheckSent();
            STUNMessage stunRequest = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            stunRequest.Header.TransactionId = Encoding.ASCII.GetBytes(candidatePair.RequestTransactionID);
            stunRequest.AddUsernameAttribute($"{RemoteIceUser}:{LocalIceUser}");
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(candidatePair.LocalPriority)));

            bool isController;
            ulong tiebreaker;
            lock (_checklistLock)
            {
                // A role conflict changes the role and the tiebreaker together (GotRoleConflictResponse).
                isController = IsController;
                tiebreaker = IceTiebreaker;
            }
            stunRequest.Attributes.Add(new STUNAttribute(
                isController ? STUNAttributeTypesEnum.IceControlling : STUNAttributeTypesEnum.IceControlled,
                NetConvert.GetBytes(tiebreaker)));

            // A 487 Role Conflict answer is acted on by the role the check claimed (RFC 8445 Section 7.2.5.1).
            candidatePair.RecordCheckRole(candidatePair.RequestTransactionID, isController);

            if (setUseCandidate)
            {
                stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.UseCandidate, null));
                candidatePair.RecordNominationCheck(candidatePair.RequestTransactionID);
            }

            byte[] stunReqBytes = stunRequest.ToByteBufferStringKey(RemoteIcePassword, true);

            if (candidatePair.LocalCandidate.type == RTCIceCandidateType.relay)
            {
                IPEndPoint relayServerEP = candidatePair.LocalCandidate.IceServer.ServerEndPoint;
                var protocol = candidatePair.LocalCandidate.IceServer.Protocol;
                SendRelay(protocol, candidatePair.RemoteCandidate.DestinationEndPoint, stunReqBytes, relayServerEP, candidatePair.LocalCandidate.IceServer);
            }
            else
            {
                IPEndPoint remoteEndPoint = candidatePair.RemoteCandidate.DestinationEndPoint;
                var sendResult = base.Send(RTPChannelSocketsEnum.RTP, remoteEndPoint, stunReqBytes);

                if (sendResult != SocketError.Success)
                {
                    logger.LogWarning("Error sending STUN server binding request to {RemoteEndPoint}. {SendResult}.", remoteEndPoint, sendResult);
                }
                else
                {
                    OnStunMessageSent?.Invoke(stunRequest, remoteEndPoint, false);
                }
            }
        }

        /// <summary>
        /// Builds and sends the connectivity check on a candidate pair that is set
        /// as the current nominated, connected pair.
        /// </summary>
        /// <param name="candidatePair">The pair to send the connectivity check on.</param>
        /// <param name="own">The connectivity checks timer of the callback sending the check. It's stopped
        /// if the pair has failed, and not the timer of an ICE restart that the application may start from
        /// its handler for the failed state.</param>
        internal void SendCheckOnConnectedPair(ChecklistEntry candidatePair, Timer own)
        {
            if (candidatePair == null)
            {
                logger.LogWarning("RTP ICE channel was requested to send a connectivity check on an empty candidate pair.");
            }
            else
            {
                if (UtcNow.Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds > FAILED_TIMEOUT_PERIOD &&
                    UtcNow.Subtract(candidatePair.LastBindingRequestReceivedAt).TotalSeconds > FAILED_TIMEOUT_PERIOD)
                {
                    int duration = (int)UtcNow.Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds;
                    logger.LogWarning("ICE RTP channel failed after {Duration:0.##}s {LocalCandidate}->{RemoteCandidate}.", duration, candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString());

                    IceConnectionState = RTCIceConnectionState.failed;
                    OnIceConnectionStateChange?.Invoke(IceConnectionState);

                    own.Dispose();
                }
                else
                {
                    if (UtcNow.Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds > DISCONNECTED_TIMEOUT_PERIOD &&
                        UtcNow.Subtract(candidatePair.LastBindingRequestReceivedAt).TotalSeconds > DISCONNECTED_TIMEOUT_PERIOD)
                    {
                        if (IceConnectionState == RTCIceConnectionState.connected)
                        {
                            int duration = (int)UtcNow.Subtract(candidatePair.LastConnectedResponseAt).TotalSeconds;
                            logger.LogWarning("ICE RTP channel disconnected after {Duration:0.##}s {LocalCandidate}->{RemoteCandidate}.", duration, candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString());

                            IceConnectionState = RTCIceConnectionState.disconnected;
                            OnIceConnectionStateChange?.Invoke(IceConnectionState);
                        }
                    }
                    else if (IceConnectionState == RTCIceConnectionState.disconnected)
                    {
                        // Only a disconnected pair connects again. The callback that called this found the channel
                        // connected or disconnected, but an ICE restart may have set its state to new since, and
                        // the pair from before the restart doesn't take the restart's state back.
                        logger.LogDebug("ICE RTP channel has re-connected {LocalCandidate}->{RemoteCandidate}.", candidatePair.LocalCandidate.ToShortString(), candidatePair.RemoteCandidate.ToShortString());

                        // Re-connected.
                        IceConnectionState = RTCIceConnectionState.connected;
                        OnIceConnectionStateChange?.Invoke(IceConnectionState);
                    }

                    if (_restartAwaitingRemoteCredentials)
                    {
                        // The remote peer nominated a pair of this end's restart before its answer
                        // with the new remote credentials has been set. A check with the old ones
                        // would be rejected, so none is sent until then.
                        return;
                    }

                    // Each check for consent has a transaction ID of its own and is sent once: one that
                    // wasn't answered isn't sent again with its ID (RFC 7675 Section 5.1). An answer to an
                    // earlier one still counts, as the pair keeps its recent IDs.
                    candidatePair.RequestTransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
                    candidatePair.MarkCheckSent();
                    candidatePair.ChecksSent++;

                    SendSTUNBindingRequest(candidatePair, false);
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

            if (GotChannelBindResponse(stunMessage, wasRelayed))
            {
                return;
            }

            // Check if the  STUN message is for an ICE server check.
            var iceServer = GetIceServerForTransactionID(stunMessage.Header.TransactionId);
            if (iceServer != null)
            {
                bool candidatesAvailable = iceServer.GotStunResponse(stunMessage, remoteEndPoint);
                if (candidatesAvailable)
                {
                    // Safe to wait here as the candidates from an ICE server will always be IP addresses only,
                    // no DNS lookups required.
                    await AddCandidatesForIceServer(iceServer).ConfigureAwait(false);
                }
            }
            else
            {
                // If the STUN message isn't for an ICE server then it needs to be matched against a remote
                // candidate and a checklist entry and if no match a "peer reflexive" candidate may need to
                // be created.
                if (stunMessage.Header.MessageType == STUNMessageTypesEnum.BindingRequest)
                {
                    GotStunBindingRequest(stunMessage, remoteEndPoint, wasRelayed, wasRelayed ? GetRelayServer(relayedBy) : null);
                }
                else if (stunMessage.Header.MessageClass == STUNClassTypesEnum.ErrorResponse ||
                         stunMessage.Header.MessageClass == STUNClassTypesEnum.SuccessResponse)
                {
                    // Correlate with request using transaction ID as per https://tools.ietf.org/html/rfc8445#section-7.2.5.
                    var matchingChecklistEntry = GetChecklistEntryForStunResponse(stunMessage.Header.TransactionId);

                    if (matchingChecklistEntry == null)
                    {
                        if (IceConnectionState != RTCIceConnectionState.connected)
                        {
                            // If the channel is connected a mismatched txid can result if the connection is very busy, i.e. streaming 1080p video,
                            // it's likely to only be transient and does not impact the connection state.
                            logger.LogWarning("ICE RTP channel received a STUN {MessageType} with a transaction ID that did not match a checklist entry.", stunMessage.Header.MessageType);
                        }
                    }
                    else if (ChecklistEntry.IsRoleConflictResponse(stunMessage))
                    {
                        GotRoleConflictResponse(matchingChecklistEntry, stunMessage, remoteEndPoint);
                    }
                    else
                    {
                        matchingChecklistEntry.GotStunResponse(stunMessage, remoteEndPoint);

                        if (matchingChecklistEntry.RemoteNominated &&
                            IceConnectionState == RTCIceConnectionState.connected &&
                            stunMessage.Header.MessageType == STUNMessageTypesEnum.BindingSuccessResponse)
                        {
                            // The check that verifies an entry the remote peer nominated after connecting.
                            SelectRemoteNominatedEntry();
                        }

                        if (_checklistState == ChecklistState.Running &&
                            stunMessage.Header.MessageType == STUNMessageTypesEnum.BindingSuccessResponse)
                        {
                            if (matchingChecklistEntry.Nominated)
                            {
                                if (matchingChecklistEntry.IsNominationCheck(Encoding.ASCII.GetString(stunMessage.Header.TransactionId)))
                                {
                                    logger.LogDebug("ICE RTP channel remote peer nominated entry from binding response {RemoteCandidate}", matchingChecklistEntry.RemoteCandidate.ToShortString());

                                    // This is the response to a connectivity check that had the "UseCandidate" attribute set.
                                    SetNominatedEntry(matchingChecklistEntry);
                                }

                                // Otherwise it's a late answer to an earlier check on the pair, one without USE-CANDIDATE,
                                // and the nomination waits for the answer to its own check (RFC 8445 Section 7.2.5.3.4).
                            }
                            else if (IsController)
                            {
                                logger.LogDebug("ICE RTP channel binding response state {State} as Controller for {RemoteCandidate}", matchingChecklistEntry.State, matchingChecklistEntry.RemoteCandidate.ToShortString());
                                ProcessNominateLogicAsController(matchingChecklistEntry);
                            }
                        }
                    }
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
        internal ulong IceTiebreaker => (ulong)Interlocked.Read(ref _iceTiebreaker);

        /// <summary>
        /// Acts on a 487 Role Conflict answer to one of our checks (RFC 8445 Section 7.2.5.1): the remote
        /// peer claims the role the check claimed and its tiebreaker won. This agent takes the other role,
        /// changes its tiebreaker, and checks the pair again claiming the new role. The pair isn't failed.
        /// </summary>
        /// <remarks>
        /// The role and the tiebreaker change before the pair goes back to Waiting, the order the RFC gives,
        /// and under the lock the checklist is processed with. A check sent on the pair between the two would
        /// claim the old role, with the new tiebreaker.
        /// </remarks>
        /// <param name="entry">The checklist entry the check was sent on.</param>
        /// <param name="response">The 487 error response.</param>
        /// <param name="remoteEndPoint">The end point the response came from.</param>
        private void GotRoleConflictResponse(ChecklistEntry entry, STUNMessage response, IPEndPoint remoteEndPoint)
        {
            // The role the check claimed, or the one held now for a check too old to be remembered.
            bool checkWasControlling = entry.GetCheckRole(Encoding.ASCII.GetString(response.Header.TransactionId)) ?? IsController;

            logger.LogDebug("ICE RTP channel role conflict response from {RemoteEndPoint} to a check claiming the {Role} role, taking the {NewRole} role.",
                remoteEndPoint, checkWasControlling ? "controlling" : "controlled", checkWasControlling ? "controlled" : "controlling");

            bool switched;
            lock (_checklistLock)
            {
                Interlocked.Exchange(ref _iceTiebreaker, (long)Crypto.GetRandomULong());
                switched = TakeRole(!checkWasControlling);

                // The pair media is using, outside a restart, carries on: its next check claims the new role.
                bool isInUse = entry == NominatedEntry && !IsNominationPending;

                if (!isInUse)
                {
                    entry.GotStunResponse(response, remoteEndPoint);
                }
            }

            if (switched)
            {
                NominateAfterRoleSwitch();
            }
        }

        /// <summary>
        /// Takes the controlling or the controlled role after a role conflict (RFC 8445 Sections 7.2.5.1 and
        /// 7.3.1.1): see <see cref="TakeRole"/> and <see cref="NominateAfterRoleSwitch"/>.
        /// </summary>
        /// <param name="controlling">True to take the controlling role, false the controlled one.</param>
        private void SwitchRole(bool controlling)
        {
            if (TakeRole(controlling))
            {
                NominateAfterRoleSwitch();
            }
        }

        /// <summary>
        /// Takes the controlling or the controlled role. The pair priorities depend on the role, so they're
        /// worked out again. Controlled, any nomination of ours not yet in use is withdrawn.
        /// </summary>
        /// <param name="controlling">True to take the controlling role, false the controlled one.</param>
        /// <returns>True if the role changed, false if it was held already.</returns>
        private bool TakeRole(bool controlling)
        {
            lock (_checklistLock)
            {
                if (IsController == controlling)
                {
                    return false;
                }

                IsController = controlling;

                foreach (var entry in _checklist)
                {
                    entry.IsLocalController = controlling;

                    if (!controlling && entry.Nominated && entry != NominatedEntry)
                    {
                        // A controlled agent doesn't nominate, so a nomination of ours still in progress is void.
                        entry.Nominated = false;
                    }
                }

                _checklist.Sort();
            }

            logger.LogDebug("ICE RTP channel switched to the {Role} role after a role conflict.", controlling ? "controlling" : "controlled");
            return true;
        }

        /// <summary>
        /// After a switch of role: controlling now, the pairs that have succeeded can be nominated.
        /// </summary>
        private void NominateAfterRoleSwitch()
        {
            if (IsController && IsNominationPending && _checklistState == ChecklistState.Running)
            {
                // Pairs that succeeded while controlled had no nomination considered for them.
                ProcessNominateLogicAsController(null);
            }
        }

        /// <summary>
        /// Detects and repairs a role conflict from a binding request (RFC 8445 Section 7.3.1.1): the remote
        /// peer claims the role this agent has. The agent with the larger tiebreaker keeps the role. When
        /// that's this agent, the request is answered with a 487 Role Conflict and goes no further.
        /// Otherwise this agent takes the other role and the request is processed.
        /// </summary>
        /// <param name="bindingRequest">The authenticated binding request.</param>
        /// <param name="remoteEndPoint">The end point the request came from.</param>
        /// <param name="wasRelayed">True if the request came through our TURN relay.</param>
        /// <param name="relayServer">The TURN server that relayed it, to answer through.</param>
        /// <returns>True if the request can be processed, false if it was answered with a 487.</returns>
        private bool ResolveRoleConflict(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
        {
            bool isController = IsController;
            var roleAttribute = bindingRequest.Attributes.FirstOrDefault(x =>
                x.AttributeType == (isController ? STUNAttributeTypesEnum.IceControlling : STUNAttributeTypesEnum.IceControlled));

            if (roleAttribute == null)
            {
                return true;
            }

            if (roleAttribute.Value == null || roleAttribute.Value.Length != 8)
            {
                // RFC 8445 Section 16.1: the attribute holds a 64 bit tiebreaker.
                logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} had a {AttributeType} attribute of {Length} bytes, rejecting.",
                    remoteEndPoint, roleAttribute.AttributeType, roleAttribute.Value?.Length ?? 0);
                SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_BAD_REQUEST, "Bad Request");
                return false;
            }

            ulong remoteTiebreaker = BinaryPrimitives.ReadUInt64BigEndian(roleAttribute.Value);

            if (IceTiebreaker >= remoteTiebreaker)
            {
                if (isController)
                {
                    // Both controlling and ours is the larger tiebreaker: this agent stays controlling.
                    logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlling role too, answering 487.", remoteEndPoint);
                    SendRoleConflictResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                    return false;
                }

                // Both controlled and ours is the larger tiebreaker: this agent becomes controlling.
                logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlled role too.", remoteEndPoint);
                SwitchRole(true);
            }
            else
            {
                if (!isController)
                {
                    // Both controlled and theirs is the larger tiebreaker: this agent stays controlled.
                    logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlled role too, answering 487.", remoteEndPoint);
                    SendRoleConflictResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                    return false;
                }

                // Both controlling and theirs is the larger tiebreaker: this agent becomes controlled.
                logger.LogDebug("ICE RTP channel role conflict, binding request from {RemoteEndPoint} claims the controlling role too.", remoteEndPoint);
                SwitchRole(false);
            }

            return true;
        }

        /// <summary>
        /// Answers a binding request with a 487 Role Conflict (RFC 8445 Section 7.3.1.1). The request has
        /// been authenticated, so the response carries a MESSAGE-INTEGRITY with the local password (RFC 8489
        /// Section 9.1.4), as well as the FINGERPRINT ICE requires (RFC 8445 Section 7.2.2).
        /// </summary>
        private void SendRoleConflictResponse(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
        {
            var response = new STUNMessage(STUNMessageTypesEnum.BindingErrorResponse);
            response.Header.TransactionId = bindingRequest.Header.TransactionId;
            response.Attributes.Add(new STUNErrorCodeAttribute(ChecklistEntry.ROLE_CONFLICT_ERROR_CODE, "Role Conflict"));
            SendBindingResponse(response, response.ToByteBufferStringKey(LocalIcePassword, true), remoteEndPoint, wasRelayed, relayServer);
        }

        /// <summary>
        /// Sends a response to a binding request, through our TURN relay if the request came through it.
        /// </summary>
        /// <param name="response">The response, for the <see cref="OnStunMessageSent"/> event.</param>
        /// <param name="responseBytes">The response's bytes.</param>
        /// <param name="remoteEndPoint">The end point the request came from.</param>
        /// <param name="wasRelayed">True if the request came through our TURN relay.</param>
        /// <param name="relayServer">The TURN server the request was relayed by.</param>
        private void SendBindingResponse(STUNMessage response, byte[] responseBytes, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
        {
            if (wasRelayed && relayServer != null)
            {
                SendRelay(relayServer.Protocol, remoteEndPoint, responseBytes, relayServer.ServerEndPoint, relayServer);
                OnStunMessageSent?.Invoke(response, remoteEndPoint, true);
            }
            else
            {
                Send(RTPChannelSocketsEnum.RTP, remoteEndPoint, responseBytes);
                OnStunMessageSent?.Invoke(response, remoteEndPoint, false);
            }
        }

        /// <summary>
        /// Whether to hold off nominating a relayed pair whose check has succeeded, as a relayed pair of
        /// higher priority is still being checked: as when the relay reached over TCP answers first and the
        /// one reached over UDP, preferred, is still to. It's held for up to
        /// <see cref="RELAYED_NOMINATION_WAIT_MS"/> from the first such success, and the checklist processing
        /// nominates the best pair that has succeeded once the better ones have failed or the wait is over.
        /// Only relayed pairs wait, and only for relayed pairs: a direct pair is nominated as soon as it
        /// succeeds, as before, and a relayed pair doesn't wait on direct pairs, whose checks to addresses
        /// it can't reach can go on for <see cref="FAILED_TIMEOUT_PERIOD"/>.
        /// </summary>
        private bool WaitForBetterRelayedPair(ChecklistEntry entry)
        {
            if (!IsRelayed(entry))
            {
                return false;
            }

            bool betterBeingChecked;
            lock (_checklistLock)
            {
                betterBeingChecked = _checklist.Any(x =>
                    x.Priority > entry.Priority &&
                    IsRelayed(x) &&
                    (x.State == ChecklistEntryState.Waiting || x.State == ChecklistEntryState.InProgress));
            }

            if (!betterBeingChecked)
            {
                return false;
            }

            var now = UtcNow;
            if (_relayedSuccessAt == DateTime.MinValue)
            {
                _relayedSuccessAt = now;
                logger.LogDebug("ICE RTP channel holding off nominating relayed pair {LocalCandidate}->{RemoteCandidate} for up to {Wait} ms, as a relayed pair of higher priority is still being checked.",
                    entry.LocalCandidate.ToShortString(), entry.RemoteCandidate.ToShortString(), RELAYED_NOMINATION_WAIT_MS);
            }

            return now.Subtract(_relayedSuccessAt).TotalMilliseconds < RELAYED_NOMINATION_WAIT_MS;
        }

        /// <summary>True if either of the pair's candidates is a relay.</summary>
        private static bool IsRelayed(ChecklistEntry entry) =>
            entry.LocalCandidate?.type == RTCIceCandidateType.relay || entry.RemoteCandidate?.type == RTCIceCandidateType.relay;

        /// <summary>
        /// Handles Nominate logic when Agent is the controller
        /// </summary>
        /// <param name="possibleMatchingCheckEntry">Optional initial ChecklistEntry.</param>
        private void ProcessNominateLogicAsController(ChecklistEntry possibleMatchingCheckEntry)
        {
            if (IsController && (IsNominationPending || !NominatedEntry.Nominated || NominatedEntry.State != ChecklistEntryState.Succeeded))
            {
                lock (_checklistLock)
                {
                    _checklist.Sort();

                    var findBetterOptionOrWait = possibleMatchingCheckEntry == null; //|| possibleMatchingCheckEntry.RemoteCandidate.type == RTCIceCandidateType.relay;
                    var nominatedCandidate = _checklist.Find(
                            x => x.Nominated
                            && x.State == ChecklistEntryState.Succeeded
                            && (x.LastCheckSentAt == DateTime.MinValue ||
                                UtcNow.Subtract(x.LastCheckSentAt).TotalSeconds <= FAILED_TIMEOUT_PERIOD));

                    //We already have a good candidate, discard our succeded candidate
                    if (nominatedCandidate != null /*&& nominatedCandidate.RemoteCandidate.type != RTCIceCandidateType.relay*/)
                    {
                        possibleMatchingCheckEntry = null;
                        findBetterOptionOrWait = false;
                    }

                    if (findBetterOptionOrWait)
                    {
                        //Search for another succeded non-nominated entries with better priority over our current object.
                        var betterOptionEntry = _checklist.Find(x =>
                           x.State == ChecklistEntryState.Succeeded &&
                            !x.Nominated &&
                            (possibleMatchingCheckEntry == null ||
                             (x.Priority > possibleMatchingCheckEntry.Priority /*&& x.RemoteCandidate.type != RTCIceCandidateType.relay*/) ||
                             possibleMatchingCheckEntry.State != ChecklistEntryState.Succeeded));

                        if (betterOptionEntry != null)
                        {
                            possibleMatchingCheckEntry = betterOptionEntry;
                            findBetterOptionOrWait = false; //possibleMatchingCheckEntry.RemoteCandidate.type == RTCIceCandidateType.relay;
                        }

                        //if we still need to find a better option, we will search for matching entries with high priority that still processing
                        if (findBetterOptionOrWait)
                        {
                            var waitOptionEntry = _checklist.Find(x =>
                                (x.State == ChecklistEntryState.InProgress || x.State == ChecklistEntryState.Waiting) &&
                                 (possibleMatchingCheckEntry == null ||
                                  (x.Priority > possibleMatchingCheckEntry.Priority /*&& x.RemoteCandidate.type != RTCIceCandidateType.relay*/) ||
                                  possibleMatchingCheckEntry.State != ChecklistEntryState.Succeeded));

                            if (waitOptionEntry != null)
                            {
                                possibleMatchingCheckEntry = null;
                            }
                        }
                    }
                }

                //Nominate Candidate if we pass in all heuristic checks from previous algorithm
                if (possibleMatchingCheckEntry != null && possibleMatchingCheckEntry.State == ChecklistEntryState.Succeeded &&
                    !WaitForBetterRelayedPair(possibleMatchingCheckEntry))
                {
                    possibleMatchingCheckEntry.Nominated = true;
                    SendConnectivityCheck(possibleMatchingCheckEntry, true);
                }
            }

            /*if (IsController && !_checklist.Any(x => x.Nominated))
            {
                // If we are the controlling ICE agent it's up to us to decide when to nominate a candidate pair to use for the connection.
                // For the lack of a more sophisticated approach use whichever pair gets the first successful STUN exchange. If needs be 
                // the selection algorithm can improve over time.

                //Find high priority succeded event
                _checklist.Sort();
                var matchingCheckEntry = _checklist.Find(x => x.State == ChecklistEntryState.Succeeded);

                //We can nominate this entry (if exists)
                if (matchingCheckEntry != null)
                {
                    matchingCheckEntry.Nominated = true;
                    SendConnectivityCheck(matchingCheckEntry, true);
                }
            }*/
        }

        /// <summary>
        /// Handles STUN binding requests received from remote candidates as part of the ICE connectivity checks.
        /// </summary>
        /// <param name="bindingRequest">The binding request received.</param>
        /// <param name="remoteEndPoint">The end point the request was received from.</param>
        /// <param name="wasRelayed">True of the request was relayed via a TURN server this ICE channel
        /// has an allocation on (i.e. an ICE server that this channel is acting as the client with).</param>
        /// <param name="relayServer">The TURN server that relayed it, which the answer goes back through
        /// and whose relay candidate it's paired with. Null if it wasn't relayed.</param>
        private void GotStunBindingRequest(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
        {
            if (_closed)
            {
                return;
            }

            if (_policy == RTCIceTransportPolicy.relay && !wasRelayed)
            {
                // If the policy is "relay only" then direct binding requests are not accepted.
                logger.LogWarning("ICE RTP channel rejecting non-relayed STUN binding request from {RemoteEndPoint}.", remoteEndPoint);
                SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_FORBIDDEN, "Forbidden");
            }
            else
            {
                var usernameAttribute = bindingRequest.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Username);
                bool hasMessageIntegrity = bindingRequest.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.MessageIntegrity);

                // The relay candidate of the server that relayed it. Read once, as an ICE restart clears them.
                var relayChecklistCandidate = wasRelayed ? GetRelayCandidate(relayServer) : null;

                if (usernameAttribute == null || !hasMessageIntegrity)
                {
                    // RFC 8489 Section 9.1.3: a request without both USERNAME and MESSAGE-INTEGRITY is rejected with a 400.
                    logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} was missing the USERNAME or MESSAGE-INTEGRITY attribute, rejecting.", remoteEndPoint);
                    SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_BAD_REQUEST, "Bad Request");
                }
                else if (!IsLocalIceUsername(usernameAttribute.Value))
                {
                    // RFC 8445 Section 7.3: the USERNAME must be two values separated by a colon, the first being the
                    // local username fragment. RFC 8489 Section 9.1.3: an invalid USERNAME is rejected with a 401.
                    logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} had a USERNAME that did not match the local ICE username fragment, rejecting.", remoteEndPoint);
                    SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_UNAUTHENTICATED, "Unauthenticated");
                }
                else if (!bindingRequest.CheckIntegrity(Encoding.UTF8.GetBytes(LocalIcePassword)))
                {
                    // RFC 8489 Section 9.1.3: a failed MESSAGE-INTEGRITY check is rejected with a 401.
                    logger.LogWarning("ICE RTP channel STUN binding request from {RemoteEndPoint} failed an integrity check, rejecting.", remoteEndPoint);
                    SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_UNAUTHENTICATED, "Unauthenticated");
                }
                else if (!ResolveRoleConflict(bindingRequest, remoteEndPoint, wasRelayed, relayServer))
                {
                    // Answered with a 487 Role Conflict (RFC 8445 Section 7.3.1.1), the request goes no further.
                }
                else if (IsBeforeRestartRemoteIceUser(GetRemoteUsernameFragment(usernameAttribute.Value)))
                {
                    // A check of the remote peer's ICE generation from before a restart: its USERNAME has the
                    // remote username fragment the restart replaced. libwebrtc sends these from the ports it
                    // gathered before the restart, until it prunes them, and they don't answer checks with
                    // the new credentials. It's answered, as media goes on over the pair in use until the
                    // restart nominates another, but nothing from it joins the restart's checklist or
                    // nominates a pair (RFC 8445 Section 9).
                    logger.LogDebug("ICE RTP channel STUN binding request from {RemoteEndPoint} is from before an ICE restart, answering it without pairing it.", remoteEndPoint);
                    SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                }
                else if (IsFromReplacedRemoteTransport(remoteEndPoint))
                {
                    logger.LogDebug("ICE RTP channel STUN binding request from {RemoteEndPoint} is from the transport the remote peer has replaced, answering it without pairing it.", remoteEndPoint);
                    SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                }
                else if (wasRelayed && relayChecklistCandidate == null)
                {
                    // Relayed by the allocation an ICE restart keeps before the restart's relay candidate from it
                    // is gathered, so there's no local candidate of this ICE generation to pair it with yet. It's
                    // answered, and paired when the remote peer checks again.
                    logger.LogDebug("ICE RTP channel relayed STUN binding request from {RemoteEndPoint} came before the relay candidate was gathered, answering it without pairing it.", remoteEndPoint);
                    SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, relayServer);
                }
                else
                {
                    ChecklistEntry matchingChecklistEntry = null;

                    // Apply the source translator if one is set. This reconciles hairpin
                    // scenarios where a peer reaches us through a TURN relay running on the
                    // same machine: the observed source IP is a local interface address but
                    // the corresponding remote candidate was advertised with the relay's
                    // public IP. Without translation we'd treat the address as a new prflx
                    // and end up with a phantom candidate that doesn't have a return path.
                    var canonicalEndPoint = RemoteEndpointTranslator?.Invoke(remoteEndPoint) ?? remoteEndPoint;

                    // Find the checklist entry for this remote candidate and update its status.
                    lock (_checklistLock)
                    {
                        // The matching checklist entry is chosen as:
                        // - The entry that has a remote candidate with an end point that matches the endpoint this STUN request came from,
                        // - And if the STUN request was relayed through a TURN server then only match is the checklist local candidate is
                        //   also a relay type. It is possible for the same remote end point to send STUN requests directly and via a TURN server.
                        matchingChecklistEntry = FindChecklistEntryForBindingRequest(
                            remoteEndPoint, canonicalEndPoint, relayChecklistCandidate);
                    }

                    // Only the current ICE generation's candidates: one from before a restart at the same end
                    // point is the remote peer reusing it, and gets a peer reflexive candidate of this generation.
                    var generationRemoteCandidates = matchingChecklistEntry == null ? GetGenerationRemoteCandidates() : null;

                    if (matchingChecklistEntry == null &&
                        !generationRemoteCandidates.Any(x => x.IsEquivalentEndPoint(RTCIceProtocol.udp, remoteEndPoint)) &&
                        !generationRemoteCandidates.Any(x => x.IsEquivalentEndPoint(RTCIceProtocol.udp, canonicalEndPoint)))
                    {
                        // This STUN request has come from a socket not in the remote ICE candidates list.
                        // Add a new remote peer reflexive candidate.
                        RTCIceCandidate peerRflxCandidate = new RTCIceCandidate(new RTCIceCandidateInit());
                        peerRflxCandidate.SetAddressProperties(RTCIceProtocol.udp, remoteEndPoint.Address, (ushort)remoteEndPoint.Port, RTCIceCandidateType.prflx, null, 0);
                        peerRflxCandidate.SetDestinationEndPoint(remoteEndPoint);
                        logger.LogDebug("Adding peer reflex ICE candidate for {RemoteEndPoint}.", remoteEndPoint);
                        _remoteCandidates.Add(peerRflxCandidate);
                        RefreshRemoteCandidatesSnapshot();

                        // Add a new entry to the check list for the new peer reflexive candidate.
                        ChecklistEntry entry = new ChecklistEntry(wasRelayed ? relayChecklistCandidate : _localChecklistCandidate,
                            peerRflxCandidate, IsController) { Clock = _readClock };
                        entry.State = ChecklistEntryState.Waiting;

                        if (wasRelayed)
                        {
                            // No need to send a TURN permissions request given this request was already successfully relayed.
                            entry.TurnPermissionsRequestSent = 1;
                            entry.TurnPermissionsResponseAt = UtcNow;
                        }

                        AddChecklistEntry(entry);

                        matchingChecklistEntry = entry;
                    }
                    else if (matchingChecklistEntry == null)
                    {
                        // A resolved known candidate can be visible before UpdateChecklist inserts its pair.
                        // Reuse or create the pair for both untranslated and translated sources.
                        var canonicalCandidate = generationRemoteCandidates.First(
                            x => x.IsEquivalentEndPoint(RTCIceProtocol.udp, canonicalEndPoint) ||
                                 x.IsEquivalentEndPoint(RTCIceProtocol.udp, remoteEndPoint));

                        ChecklistEntry entry;
                        lock (_checklistLock)
                        {
                            entry = FindChecklistEntryForBindingRequest(
                                remoteEndPoint, canonicalEndPoint, relayChecklistCandidate);
                            if (entry == null)
                            {
                                entry = new ChecklistEntry(wasRelayed ? relayChecklistCandidate : _localChecklistCandidate,
                                    canonicalCandidate, IsController) { Clock = _readClock };
                                entry.State = ChecklistEntryState.Waiting;
                                if (wasRelayed)
                                {
                                    entry.TurnPermissionsRequestSent = 1;
                                    entry.TurnPermissionsResponseAt = UtcNow;
                                }
                                AddChecklistEntry(entry);
                            }
                        }
                        matchingChecklistEntry = entry;
                    }

                    if (matchingChecklistEntry == null)
                    {
                        logger.LogWarning("ICE RTP channel STUN request matched a remote candidate but NOT a checklist entry.");
                        SendBindingErrorResponse(bindingRequest, remoteEndPoint, STUN_ERROR_SERVER_ERROR, "Server Error");
                    }
                    else
                    {
                        // The UseCandidate attribute is only meant to be set by the "Controller" peer. This implementation
                        // will accept it irrespective of the peer roles. If the remote peer wants us to use a certain remote
                        // end point then so be it.
                        if (bindingRequest.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate))
                        {
                            if (IceConnectionState != RTCIceConnectionState.connected)
                            {
                                // If we are the "controlled" agent and get a "use candidate" attribute that sets the matching candidate as nominated 
                                // as per https://tools.ietf.org/html/rfc8445#section-7.3.1.5.
                                logger.LogDebug("ICE RTP channel remote peer nominated entry from binding request: {RemoteCandidate}.", matchingChecklistEntry.RemoteCandidate.ToShortString());
                                matchingChecklistEntry.RemoteNominated = true;
                                SetNominatedEntry(matchingChecklistEntry);
                            }
                            else if (!matchingChecklistEntry.RemoteCandidate.IsEquivalent(NominatedEntry.RemoteCandidate))
                            {
                                // The remote peer nominates another entry. A controlling peer may nominate several
                                // (Chrome keeps nominating every pair it rates at least as good as its selected one),
                                // so switching on each nomination flips the destination between them, and switching
                                // to one we cannot reach loses the media. Only entries verified by our own check
                                // qualify, and the highest priority of those is used, as per
                                // https://tools.ietf.org/html/rfc8445#section-8.1.1.
                                //
                                // Both ends of the choice are checked: the entry nominated, and the one in use,
                                // which may be why the peer moved (a network change). One that stops answering
                                // loses its claim (IsStillAnswering), so the peer's next nomination moves us off it.
                                matchingChecklistEntry.RemoteNominated = true;
                                RecheckForRenomination(matchingChecklistEntry);
                                RecheckForRenomination(NominatedEntry);
                                SelectRemoteNominatedEntry();
                            }
                        }

                        matchingChecklistEntry.LastBindingRequestReceivedAt = UtcNow;
                        matchingChecklistEntry.BindingRequestsReceived++;

                        SendBindingSuccessResponse(bindingRequest, remoteEndPoint, wasRelayed, matchingChecklistEntry.LocalCandidate.IceServer);
                    }
                }
            }
        }

        /// <summary>
        /// Answers an authenticated binding request with a success response carrying the address it came
        /// from (RFC 8445 Section 7.3.1.2).
        /// </summary>
        private void SendBindingSuccessResponse(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, bool wasRelayed, IceServer relayServer)
        {
            STUNMessage stunResponse = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
            stunResponse.Header.TransactionId = bindingRequest.Header.TransactionId;
            stunResponse.AddXORMappedAddressAttribute(remoteEndPoint.Address, remoteEndPoint.Port);
            SendBindingResponse(stunResponse, stunResponse.ToByteBufferStringKey(LocalIcePassword, true), remoteEndPoint, wasRelayed, relayServer);
        }

        /// <summary>
        /// The remote username fragment in a binding request's USERNAME, the part after the colon (RFC 8445
        /// Section 7.2.2), or null if it has none.
        /// </summary>
        private static string GetRemoteUsernameFragment(byte[] usernameValue)
        {
            if (usernameValue == null)
            {
                return null;
            }

            string username = Encoding.UTF8.GetString(usernameValue);
            int colonIndex = username.IndexOf(':');
            return colonIndex >= 0 ? username.Substring(colonIndex + 1) : null;
        }

        /// <summary>
        /// Sends a STUN binding error response. RFC 8489 Section 14.8 requires an error response to carry an
        /// ERROR-CODE, and RFC 8445 Section 7.2.2 requires ICE responses to carry a FINGERPRINT.
        /// </summary>
        private void SendBindingErrorResponse(STUNMessage bindingRequest, IPEndPoint remoteEndPoint, int errorCode, string reasonPhrase)
        {
            STUNMessage stunErrResponse = new STUNMessage(STUNMessageTypesEnum.BindingErrorResponse);
            stunErrResponse.Header.TransactionId = bindingRequest.Header.TransactionId;
            stunErrResponse.Attributes.Add(new STUNErrorCodeAttribute(errorCode, reasonPhrase));
            Send(RTPChannelSocketsEnum.RTP, remoteEndPoint, stunErrResponse.ToByteBuffer(null, true));

            OnStunMessageSent?.Invoke(stunErrResponse, remoteEndPoint, false);
        }

        /// <summary>
        /// Checks the USERNAME of a received binding request as per RFC 8445 Section 7.3. It must consist
        /// of two values separated by a colon, the first of which is the local ICE username fragment.
        /// </summary>
        private bool IsLocalIceUsername(byte[] usernameValue)
        {
            if (usernameValue == null || string.IsNullOrEmpty(LocalIceUser))
            {
                return false;
            }

            string username = Encoding.UTF8.GetString(usernameValue);
            int colonIndex = username.IndexOf(':');

            return colonIndex == LocalIceUser.Length &&
                string.CompareOrdinal(username, 0, LocalIceUser, 0, colonIndex) == 0;
        }

        // The caller holds _checklistLock so lookup and conditional insertion share one critical section.
        private ChecklistEntry FindChecklistEntryForBindingRequest(
            IPEndPoint remoteEndPoint, IPEndPoint canonicalEndPoint, RTCIceCandidate relayCandidate)
        {
            // A relayed request is matched only to an entry of the relay candidate of the server that
            // relayed it, a direct one only to a direct entry: the same remote end point can reach us
            // directly and through each relay.
            return _checklist.FirstOrDefault(x =>
                (x.RemoteCandidate.IsEquivalentEndPoint(RTCIceProtocol.udp, remoteEndPoint) ||
                 x.RemoteCandidate.IsEquivalentEndPoint(RTCIceProtocol.udp, canonicalEndPoint)) &&
                (relayCandidate == null ? x.LocalCandidate.type != RTCIceCandidateType.relay : x.LocalCandidate == relayCandidate));
        }

        /// <summary>
        /// Attempts to get the matching checklist entry for the transaction ID in a STUN response.
        /// </summary>
        /// <param name="transactionID">The STUN response transaction ID.</param>
        /// <returns>A checklist entry or null if there was no match.</returns>
        private ChecklistEntry GetChecklistEntryForStunResponse(byte[] transactionID)
        {
            string txID = Encoding.ASCII.GetString(transactionID);
            ChecklistEntry matchingChecklistEntry = null;

            lock (_checklistLock)
            {
                matchingChecklistEntry = _checklist.Where(x => x.IsTransactionIDMatch(txID)).FirstOrDefault();
            }

            return matchingChecklistEntry;
        }

        /// <summary>
        /// Checks a STUN response transaction ID to determine if it matches a check being carried
        /// out for an ICE server.
        /// </summary>
        /// <param name="transactionID">The transaction ID from the STUN response.</param>
        /// <returns>If found a matching state object or null if not.</returns>
        private IceServer GetIceServerForTransactionID(byte[] transactionID)
        {
            if (_iceServerResolver.IceServers.Count() == 0)
            {
                return null;
            }
            else
            {
                string txID = Encoding.ASCII.GetString(transactionID);

                var entry = _iceServerResolver.IceServers
                           .Where(x => x.Value.IsTransactionIDMatch(txID))
                           .SingleOrDefault();

                if (!entry.Equals(default(KeyValuePair<STUNUri, IceServer>)))
                {
                    return entry.Value;
                }
                else
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Sends a STUN binding request to an ICE server.
        /// </summary>
        /// <param name="iceServer">The ICE server to send the request to.</param>
        /// <returns>The result of the send attempt. Note this is the return code from the
        /// socket send call and not the result code from the STUN response.</returns>
        private SocketError SendStunBindingRequest(IceServer iceServer)
        {
            iceServer.OutstandingRequestsSent += 1;
            iceServer.LastRequestSentAt = UtcNow;

            // Send a STUN binding request.
            STUNMessage stunRequest = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            stunRequest.Header.TransactionId = Encoding.ASCII.GetBytes(iceServer.TransactionID);

            byte[] stunReqBytes = null;

            if (iceServer.Nonce != null && iceServer.Realm != null && iceServer._username != null && iceServer._password != null)
            {
                stunReqBytes = GetAuthenticatedStunRequest(stunRequest, iceServer._username, iceServer.Realm, iceServer._password, iceServer.Nonce);
            }
            else
            {
                stunReqBytes = stunRequest.ToByteBuffer(null, false);
            }

            var sendResult = iceServer.Protocol == ProtocolType.Tcp ?
                                SendOverTCP(iceServer, stunReqBytes) :
                                base.Send(RTPChannelSocketsEnum.RTP, iceServer.ServerEndPoint, stunReqBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending STUN server binding request {OutstandingRequestsSent} for {Uri} to {ServerEndPoint}. {SendResult}.",
                    iceServer.OutstandingRequestsSent, iceServer._uri, iceServer.ServerEndPoint, sendResult);
            }
            else
            {
                OnStunMessageSent?.Invoke(stunRequest, iceServer.ServerEndPoint, false);
            }

            return sendResult;
        }

        /// <summary>
        /// Sends an allocate request to a TURN server.
        /// </summary>
        /// <param name="iceServer">The TURN server to send the request to.</param>
        /// <returns>The result from the socket send (not the response code from the TURN server).</returns>
        private SocketError SendTurnAllocateRequest(IceServer iceServer)
        {
            iceServer.OutstandingRequestsSent += 1;
            iceServer.LastRequestSentAt = UtcNow;

            STUNMessage allocateRequest = new STUNMessage(STUNMessageTypesEnum.Allocate);
            allocateRequest.Header.TransactionId = Encoding.ASCII.GetBytes(iceServer.TransactionID);
            allocateRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.RequestedTransport, STUNAttributeConstants.UdpTransportType));
            allocateRequest.Attributes.Add(
                new STUNAttribute(STUNAttributeTypesEnum.RequestedAddressFamily,
                iceServer.ServerEndPoint.AddressFamily == AddressFamily.InterNetwork ?
                STUNAttributeConstants.IPv4AddressFamily : STUNAttributeConstants.IPv6AddressFamily));

            byte[] allocateReqBytes = null;

            if (iceServer.Nonce != null && iceServer.Realm != null && iceServer._username != null && iceServer._password != null)
            {
                allocateReqBytes = GetAuthenticatedStunRequest(allocateRequest, iceServer._username, iceServer.Realm, iceServer._password, iceServer.Nonce);
            }
            else
            {
                allocateReqBytes = allocateRequest.ToByteBuffer(null, false);
            }

            var sendResult = iceServer.Protocol == ProtocolType.Tcp ?
                                SendOverTCP(iceServer, allocateReqBytes) :
                                base.Send(RTPChannelSocketsEnum.RTP, iceServer.ServerEndPoint, allocateReqBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending TURN Allocate request {OutstandingRequestsSent} for {Uri} to {ServerEndPoint}. {SendResult}.",
                    iceServer.OutstandingRequestsSent, iceServer._uri, iceServer.ServerEndPoint, sendResult);
            }
            else
            {
                OnStunMessageSent?.Invoke(allocateRequest, iceServer.ServerEndPoint, false);
            }

            return sendResult;
        }

        /// <summary>
        /// Sends an allocate request to a TURN server.
        /// </summary>
        /// <param name="iceServer">The TURN server to send the request to.</param>
        /// <returns>The result from the socket send (not the response code from the TURN server).</returns>
        private SocketError SendTurnRefreshRequest(IceServer iceServer)
        {
            iceServer.OutstandingRequestsSent += 1;
            iceServer.LastRequestSentAt = UtcNow;

            STUNMessage allocateRequest = new STUNMessage(STUNMessageTypesEnum.Refresh);
            allocateRequest.Header.TransactionId = Encoding.ASCII.GetBytes(iceServer.TransactionID);
            //allocateRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, 3600));
            allocateRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, ALLOCATION_TIME_TO_EXPIRY_VALUE));

            allocateRequest.Attributes.Add(
                new STUNAttribute(STUNAttributeTypesEnum.RequestedAddressFamily,
                iceServer.ServerEndPoint.AddressFamily == AddressFamily.InterNetwork ?
                STUNAttributeConstants.IPv4AddressFamily : STUNAttributeConstants.IPv6AddressFamily));

            byte[] allocateReqBytes = null;

            if (iceServer.Nonce != null && iceServer.Realm != null && iceServer._username != null && iceServer._password != null)
            {
                allocateReqBytes = GetAuthenticatedStunRequest(allocateRequest, iceServer._username, iceServer.Realm, iceServer._password, iceServer.Nonce);
            }
            else
            {
                allocateReqBytes = allocateRequest.ToByteBuffer(null, false);
            }

            var sendResult = iceServer.Protocol == ProtocolType.Tcp ?
                                SendOverTCP(iceServer, allocateReqBytes) :
                                base.Send(RTPChannelSocketsEnum.RTP, iceServer.ServerEndPoint, allocateReqBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending TURN Refresh request {OutstandingRequestsSent} for {Uri} to {ServerEndPoint}. {SendResult}.",
                    iceServer.OutstandingRequestsSent, iceServer._uri, iceServer.ServerEndPoint, sendResult);
            }
            else
            {
                OnStunMessageSent?.Invoke(allocateRequest, iceServer.ServerEndPoint, false);
            }

            return sendResult;
        }

        /// <summary>
        /// Sends a create permissions request to a TURN server for a peer end point.
        /// </summary>
        /// <param name="transactionID">The transaction ID to set on the request. This
        /// gets used to match responses back to the sender.</param>
        /// <param name="iceServer">The ICE server to send the request to.</param>
        /// <param name="peerEndPoint">The peer end point to request the channel bind for.</param>
        /// <returns>The result from the socket send (not the response code from the TURN server).</returns>
        private SocketError SendTurnCreatePermissionsRequest(string transactionID, IceServer iceServer, IPEndPoint peerEndPoint)
        {
            STUNMessage permissionsRequest = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
            permissionsRequest.Header.TransactionId = Encoding.ASCII.GetBytes(transactionID);
            permissionsRequest.Attributes.Add(new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORPeerAddress, peerEndPoint.Port, peerEndPoint.Address, permissionsRequest.Header.TransactionId));

            byte[] createPermissionReqBytes = null;

            if (iceServer.Nonce != null && iceServer.Realm != null && iceServer._username != null && iceServer._password != null)
            {
                createPermissionReqBytes = GetAuthenticatedStunRequest(permissionsRequest, iceServer._username, iceServer.Realm, iceServer._password, iceServer.Nonce);
            }
            else
            {
                createPermissionReqBytes = permissionsRequest.ToByteBuffer(null, false);
            }

            var sendResult = iceServer.Protocol == ProtocolType.Tcp ?
                                SendOverTCP(iceServer, createPermissionReqBytes) :
                                base.Send(RTPChannelSocketsEnum.RTP, iceServer.ServerEndPoint, createPermissionReqBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending TURN Create Permissions request {OutstandingRequestsSent} for {Uri} to {ServerEndPoint}. {SendResult}.",
                    iceServer.OutstandingRequestsSent, iceServer._uri, iceServer.ServerEndPoint, sendResult);
            }
            else
            {
                OnStunMessageSent?.Invoke(permissionsRequest, iceServer.ServerEndPoint, false);
            }

            return sendResult;
        }

        /// <summary>
        /// Sends a message to a TURN or STUN server over the TCP or TLS connection to it, connecting first
        /// if need be. The message is queued, and sent as soon as the connection can take it: see
        /// <see cref="TurnTcpSendQueue"/>. It's never dropped for want of time.
        /// </summary>
        /// <param name="iceServer">The server.</param>
        /// <param name="buffer">The message, framed for the server.</param>
        /// <returns>The result of connecting and queueing the message. Like a datagram's, it says nothing
        /// about whether the message arrives.</returns>
        protected virtual SocketError SendOverTCP(IceServer iceServer, byte[] buffer)
        {
            return SendOverTCP(iceServer, buffer, false);
        }

        /// <summary>
        /// A TURN channel bound, or being bound, to a peer (RFC 8656 Section 12). Once bound, data to and
        /// from the peer goes in ChannelData, with a 4 byte header, instead of Send and Data indications,
        /// with 36 bytes. Changed under its own lock, by the TURN refresh timer and by responses.
        /// </summary>
        internal sealed class TurnChannelBinding
        {
            public TurnChannelBinding(IceServer iceServer, IPEndPoint peer, ushort channelNumber)
            {
                IceServer = iceServer;
                Peer = peer;
                ChannelNumber = channelNumber;
            }

            /// <summary>The TURN server the channel is on.</summary>
            public IceServer IceServer { get; }

            /// <summary>The peer the channel is bound to.</summary>
            public IPEndPoint Peer { get; }

            /// <summary>The channel number, 0x4000 to 0x4FFF.</summary>
            public ushort ChannelNumber { get; }

            /// <summary>The transaction ID of the ChannelBind request awaiting a response, if any.</summary>
            public string TransactionID { get; set; }

            /// <summary>The ChannelBind requests sent since the last response.</summary>
            public int RequestsSent { get; set; }

            /// <summary>When the last ChannelBind request was sent, UTC.</summary>
            public DateTime RequestSentAt { get; set; } = DateTime.MinValue;

            /// <summary>When the channel was last bound or refreshed, UTC, or MinValue if it never was.</summary>
            public DateTime BoundAt { get; set; } = DateTime.MinValue;

            /// <summary>Set if the server refused the channel or never answered: data to the peer goes on in
            /// Send indications.</summary>
            public bool Failed { get; set; }

            /// <summary>
            /// Whether data to the peer can go in ChannelData now: the channel was bound and hasn't
            /// expired.
            /// </summary>
            public bool IsUsable(DateTime utcNow) =>
                !Failed && BoundAt != DateTime.MinValue && (utcNow - BoundAt).TotalSeconds < TURN_CHANNEL_USE_SECONDS;
        }

        /// <summary>
        /// The channel to send data to a peer in, if one is bound to it on that TURN server.
        /// </summary>
        private TurnChannelBinding GetUsableChannelBinding(IceServer iceServer, IPEndPoint peer)
        {
            var binding = _mediaChannelBinding;
            return binding != null && binding.IceServer == iceServer && binding.Peer.Equals(peer) && binding.IsUsable(UtcNow) ?
                binding : null;
        }

        /// <summary>
        /// Binds a TURN channel to the peer the nominated relay pair sends to, and refreshes it before it
        /// expires, so that relayed data goes in ChannelData (RFC 8656 Section 12). Until it's bound, or if
        /// the server refuses it, data goes in Send indications. Called by the TURN refresh timer.
        /// </summary>
        /// <param name="entry">The nominated checklist entry.</param>
        private void MaintainChannelBinding(ChecklistEntry entry)
        {
            var iceServer = entry?.LocalCandidate?.IceServer;
            var peer = entry?.RemoteCandidate?.DestinationEndPoint;

            // The binding also installs a permission for the peer, but the permission is made first, as
            // it is for the connectivity checks, so a server that refuses the peer is known about.
            if (entry == null || entry.LocalCandidate.type != RTCIceCandidateType.relay || iceServer == null || peer == null ||
                entry.TurnPermissionsResponseAt == DateTime.MinValue || entry.State == ChecklistEntryState.Failed)
            {
                return;
            }

            var binding = _mediaChannelBinding;
            if (binding == null || binding.IceServer != iceServer || !binding.Peer.Equals(peer))
            {
                // The timer's callbacks can overlap, if a send is slow to connect.
                lock (_channelBindings)
                {
                    binding = _channelBindings.Values.FirstOrDefault(x => x.IceServer == iceServer && x.Peer.Equals(peer));

                    if (binding == null)
                    {
                        if (_nextChannelNumber > TurnChannelData.MAX_CHANNEL_NUMBER)
                        {
                            // A channel can't be bound to another peer, or rebound, within its lifetime (RFC
                            // 8656 Section 12), so a channel number is never reused. 4096 of them won't run out.
                            return;
                        }

                        binding = new TurnChannelBinding(iceServer, peer, (ushort)_nextChannelNumber++);
                        _channelBindings.TryAdd(binding.ChannelNumber, binding);
                    }

                    _mediaChannelBinding = binding;
                }
            }

            lock (binding)
            {
                if (binding.Failed)
                {
                    return;
                }

                var now = UtcNow;

                if (binding.RequestsSent > 0)
                {
                    if ((now - binding.RequestSentAt).TotalSeconds < TURN_CHANNEL_RETRY_SECONDS)
                    {
                        return;
                    }
                    else if (binding.RequestsSent >= TURN_CHANNEL_MAX_REQUESTS)
                    {
                        binding.Failed = true;
                        logger.LogWarning("ICE RTP channel TURN server {Uri} didn't answer {Requests} ChannelBind requests for channel 0x{ChannelNumber:X4} to peer {Peer}: relayed data goes on in Send indications.",
                            iceServer._uri, binding.RequestsSent, (int)binding.ChannelNumber, peer);
                        return;
                    }

                    // A retransmission, with the same transaction ID (RFC 8489 Section 6.2.1).
                    SendTurnChannelBindRequest(binding, false);
                }
                else if (binding.BoundAt == DateTime.MinValue || (now - binding.BoundAt).TotalSeconds >= TURN_CHANNEL_REFRESH_SECONDS)
                {
                    SendTurnChannelBindRequest(binding, true);
                }
            }
        }

        /// <summary>
        /// Sends a ChannelBind request, to bind a channel to a peer or to refresh it. Must be called with
        /// the binding's lock held.
        /// </summary>
        /// <param name="binding">The channel.</param>
        /// <param name="newTransaction">True for a new request, false to send the last one again.</param>
        private SocketError SendTurnChannelBindRequest(TurnChannelBinding binding, bool newTransaction)
        {
            var iceServer = binding.IceServer;

            if (newTransaction || binding.TransactionID == null)
            {
                binding.TransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
            }

            binding.RequestsSent++;
            binding.RequestSentAt = UtcNow;

            var request = new STUNMessage(STUNMessageTypesEnum.ChannelBind);
            request.Header.TransactionId = Encoding.ASCII.GetBytes(binding.TransactionID);
            // The channel number, then two bytes reserved for future use (RFC 8656 Section 18.1).
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.ChannelNumber, (uint)binding.ChannelNumber << 16));
            request.Attributes.Add(new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORPeerAddress, binding.Peer.Port, binding.Peer.Address, request.Header.TransactionId));

            byte[] requestBytes = iceServer.Nonce != null && iceServer.Realm != null && iceServer._username != null && iceServer._password != null ?
                GetAuthenticatedStunRequest(request, iceServer._username, iceServer.Realm, iceServer._password, iceServer.Nonce) :
                request.ToByteBuffer(null, false);

            logger.LogDebug("ICE RTP channel sending TURN ChannelBind request {Requests} for channel 0x{ChannelNumber:X4} to peer {Peer} to server {Uri}.",
                binding.RequestsSent, (int)binding.ChannelNumber, binding.Peer, iceServer._uri);

            var sendResult = iceServer.Protocol == ProtocolType.Tcp ?
                SendOverTCP(iceServer, requestBytes, false) :
                base.Send(RTPChannelSocketsEnum.RTP, iceServer.ServerEndPoint, requestBytes);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending TURN ChannelBind request to {Uri} at {ServerEndPoint}. {SendResult}.", iceServer._uri, iceServer.ServerEndPoint, sendResult);
            }
            else
            {
                OnStunMessageSent?.Invoke(request, iceServer.ServerEndPoint, false);
            }

            return sendResult;
        }

        /// <summary>
        /// Acts on a response to a ChannelBind request: the channel is bound, or refreshed, or the
        /// request is made again with the server's new nonce, or, if the server refuses it, relayed data
        /// goes on in Send indications.
        /// </summary>
        /// <param name="response">The STUN message received.</param>
        /// <param name="wasRelayed">True if it came through the relay from a peer, which no
        /// response to a request of ours does.</param>
        /// <returns>True if the message was a ChannelBind response, whether or not it matched a request.</returns>
        private bool GotChannelBindResponse(STUNMessage response, bool wasRelayed)
        {
            var messageType = response.Header.MessageType;
            if (messageType != STUNMessageTypesEnum.ChannelBindSuccessResponse && messageType != STUNMessageTypesEnum.ChannelBindErrorResponse)
            {
                return false;
            }

            string txID = Encoding.ASCII.GetString(response.Header.TransactionId);
            var binding = wasRelayed ? null : _channelBindings.Values.FirstOrDefault(x => x.TransactionID == txID);

            if (binding == null)
            {
                logger.LogDebug("ICE RTP channel received a TURN {MessageType} that didn't match a request.", messageType);
                return true;
            }

            lock (binding)
            {
                if (binding.TransactionID != txID)
                {
                    return true;
                }

                binding.TransactionID = null;

                if (messageType == STUNMessageTypesEnum.ChannelBindSuccessResponse)
                {
                    bool isNew = binding.BoundAt == DateTime.MinValue;
                    binding.BoundAt = UtcNow;
                    binding.RequestsSent = 0;

                    if (isNew)
                    {
                        logger.LogDebug("ICE RTP channel TURN channel 0x{ChannelNumber:X4} bound to peer {Peer} on {Uri}: relayed data now goes in ChannelData.",
                            (int)binding.ChannelNumber, binding.Peer, binding.IceServer._uri);
                    }
                    else
                    {
                        logger.LogDebug("ICE RTP channel TURN channel 0x{ChannelNumber:X4} to peer {Peer} refreshed.", (int)binding.ChannelNumber, binding.Peer);
                    }
                }
                else
                {
                    var error = response.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

                    if (error != null && (error.ErrorCode == IceServer.STUN_UNAUTHORISED_ERROR_CODE || error.ErrorCode == IceServer.STUN_STALE_NONCE_ERROR_CODE) &&
                        binding.RequestsSent < TURN_CHANNEL_MAX_REQUESTS)
                    {
                        // A challenge, or a nonce that has gone stale: the request is made again with the new one.
                        binding.IceServer.SetAuthenticationFields(response);
                        SendTurnChannelBindRequest(binding, true);
                    }
                    else
                    {
                        binding.Failed = true;
                        logger.LogWarning("ICE RTP channel TURN server {Uri} refused channel 0x{ChannelNumber:X4} for peer {Peer} ({ErrorCode} {Reason}): relayed data goes on in Send indications.",
                            binding.IceServer._uri, (int)binding.ChannelNumber, binding.Peer, error?.ErrorCode, error?.ReasonPhrase);
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Takes TURN ChannelData off the RTP socket, or a TCP or TLS connection to a TURN server, before
        /// the RTP channel sees it: the data in it goes on as if it had come from the peer the channel is
        /// bound to, the way data in a Data indication does. For a TURN Data indication, which the RTP
        /// channel unwraps, notes which TURN server relayed it while it's passed on, so that a binding
        /// request in it is answered through, and paired with the relay candidate of, that server (see
        /// <see cref="t_relayingServer"/>).
        /// </summary>
        /// <remarks>
        /// TURN servers reached over UDP and over TCP can share an address and port (Cloudflare's do), so
        /// the socket says which: a datagram on the RTP socket is from a UDP server, a message on a TCP
        /// connection from the server the connection is to, and one from a TLS connection's read loop
        /// (which passes no receiver) from a TLS server.
        /// </remarks>
        protected override void OnRTPPacketReceived(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
        {
            if (packet != null && packet.Length >= TurnChannelData.HEADER_LENGTH && TurnChannelData.IsChannelData(packet[0]))
            {
                GotChannelData(receiver, localPort, remoteEndPoint, packet);
            }
            else if (packet != null && packet.Length >= 2 && packet[0] == 0x00 && packet[1] == 0x17)
            {
                var previous = t_relayingServer;
                t_relayingServer = FindRelayingServer(receiver, remoteEndPoint);

                try
                {
                    base.OnRTPPacketReceived(receiver, localPort, remoteEndPoint, packet);
                }
                finally
                {
                    t_relayingServer = previous;
                }
            }
            else
            {
                base.OnRTPPacketReceived(receiver, localPort, remoteEndPoint, packet);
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

            if (!_channelBindings.TryGetValue(channelNumber, out var binding))
            {
                // A channel that was never bound: silently discarded (RFC 8656 Section 12.6).
                return;
            }

            bool fromServer;
            if (receiver is IceTcpReceiver)
            {
                // A TCP connection's receive doesn't give the far end's address, but it is the server's
                // connection.
                fromServer = m_rtpTcpReceiverByUri.TryGetValue(binding.IceServer._uri, out var serverReceiver) && serverReceiver == receiver;
            }
            else
            {
                // A datagram on the RTP socket, or a message on a TLS connection, whose read loop gives the
                // server's address.
                fromServer = IsSameEndPoint(remoteEndPoint, binding.IceServer.ServerEndPoint);
            }

            if (!fromServer)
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

            // The channel is on one TURN server, which relayed it.
            var previous = t_relayingServer;
            t_relayingServer = binding.IceServer;

            try
            {
                DispatchReceivedPacket(localPort, binding.Peer, data, true);
            }
            finally
            {
                t_relayingServer = previous;
            }
        }

        private static bool IsSameEndPoint(IPEndPoint a, IPEndPoint b)
        {
            if (a == null || b == null || a.Port != b.Port)
            {
                return false;
            }

            var addressA = a.Address.IsIPv4MappedToIPv6 ? a.Address.MapToIPv4() : a.Address;
            var addressB = b.Address.IsIPv4MappedToIPv6 ? b.Address.MapToIPv4() : b.Address;
            return addressA.Equals(addressB);
        }

        /// <summary>
        /// Sends a message to a TURN or STUN server over the TCP or TLS connection to it, connecting first
        /// if need be.
        /// </summary>
        /// <param name="iceServer">The server.</param>
        /// <param name="buffer">The message, framed for the server.</param>
        /// <param name="isMedia">True for a message carrying RTP for the peer, which is dropped if the
        /// connection can't send it within <see cref="TURN_TCP_MAX_MEDIA_DELAY"/>, as it would be lost
        /// over UDP. Anything else is sent however long it waits.</param>
        /// <returns>The result of connecting and queueing the message. RTP the queue had no room for
        /// still reports success, as a datagram the network drops would.</returns>
        private SocketError SendOverTCP(IceServer iceServer, byte[] buffer, bool isMedia)
        {
            IPEndPoint dstEndPoint = iceServer?.ServerEndPoint;
            if (IsClosed)
            {
                return SocketError.Disconnecting;
            }
            else if (dstEndPoint == null)
            {
                throw new ArgumentException("dstEndPoint", "An empty destination was specified to Send in RTPChannel.");
            }
            else if (buffer == null || buffer.Length == 0)
            {
                throw new ArgumentException("buffer", "The buffer must be set and non empty for Send in RTPChannel.");
            }
            else if (IPAddress.Any.Equals(dstEndPoint.Address) || IPAddress.IPv6Any.Equals(dstEndPoint.Address))
            {
                logger.LogWarning("The destination address for Send in RTPChannel cannot be {Address}.", dstEndPoint.Address);
                return SocketError.DestinationAddressRequired;
            }
            else
            {
                try
                {
                    //Connect to destination
                    RtpTcpSocketByUri.TryGetValue(iceServer?._uri, out Socket sendSocket);
                    //LastRtpDestination = dstEndPoint;

                    if (sendSocket == null)
                    {
                        return SocketError.Fault;
                    }

                    // The server's end point as the rest of the channel knows it, for the TLS read loop's
                    // packets. The connection itself goes through the NAT64 gateway on an IPv6-only network.
                    IPEndPoint serverEndPoint = dstEndPoint;
                    if (sendSocket.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        dstEndPoint = Nat64.ToNetwork(dstEndPoint);
                    }

                    //Prevent Send to IPV4 while socket is IPV6 (Mono Error)
                    if (dstEndPoint.AddressFamily == AddressFamily.InterNetwork && sendSocket.AddressFamily != dstEndPoint.AddressFamily)
                    {
                        dstEndPoint = new IPEndPoint(dstEndPoint.Address.MapToIPv6(), dstEndPoint.Port);
                    }

                    Func<IPEndPoint, IPEndPoint, bool> equals = (IPEndPoint e1, IPEndPoint e2) =>
                    {
                        return e1.Port == e2.Port && e1.Address.Equals(e2.Address);
                    };

                    bool isTls = iceServer._uri.Scheme == STUNSchemesEnum.turns || iceServer._uri.Scheme == STUNSchemesEnum.stuns;
                    if (isTls)
                    {
                        // --- TLS PATH (TURNS / STUNS) ---
                        // SslStream.Write is not thread-safe, and the lazy handshake/connect
                        // must also be atomic so two threads don't both create a stream.
                        var writeLock = _tlsWriteLocks.GetOrAdd(iceServer._uri, _ => new SemaphoreSlim(1, 1));
                        writeLock.Wait();
                        try
                        {
                            if (!_tlsStreams.TryGetValue(iceServer._uri, out SslStream sslStream))
                            {
                                // Connect the raw socket if needed
                                if (!sendSocket.Connected)
                                {
                                    sendSocket.Connect(dstEndPoint);
                                }

                                // The server has to prove it's the one in the URI: a client of STUN or TURN over
                                // TLS must verify the server's identity (RFC 8489 Section 6.2.2). Unless the
                                // application checks the certificate itself, it has to be valid for the URI's host
                                // name, which AuthenticateAsClient is given, and chain to a trusted root.
                                var uri = iceServer._uri;
                                var certificateValidation = _iceServerCertificateValidation ??
                                    ((sender, certificate, chain, errors) => IsIceServerCertificateValid(uri, certificate, errors));

                                sslStream = new SslStream(new NetworkStream(sendSocket, false), false, certificateValidation, null);

                                try
                                {
                                    // Perform TLS handshake using the hostname from the URI for SNI/cert match.
                                    sslStream.AuthenticateAsClient(iceServer._uri.Host);

                                    _tlsStreams.TryAdd(iceServer._uri, sslStream);
                                    logger.LogDebug("TLS handshake successful for {Uri}", iceServer._uri);

                                    // Start a dedicated read loop for this SSL stream
                                    _ = StartTlsReadLoop(iceServer._uri, sslStream, serverEndPoint);
                                }
                                catch (Exception tlsEx)
                                {
                                    logger.LogError(tlsEx, "TLS handshake failed for {Uri}: {Message}", iceServer._uri, tlsEx.Message);
                                    sslStream.Dispose();
                                    return SocketError.SocketError;
                                }
                            }
                        }
                        finally
                        {
                            writeLock.Release();
                        }

                        // The queue's writer writes to the SSL stream, serialised by the same lock. Writing
                        // here instead would block the caller, an audio or video sender, for as long as the
                        // connection is stalled.
                        var tlsQueue = GetTcpSendQueue(iceServer._uri, () => new TlsStreamTarget(this, iceServer._uri, sendSocket));
                        if (!tlsQueue.Enqueue(buffer, isMedia) && tlsQueue.IsDisposed)
                        {
                            return SocketError.Disconnecting;
                        }
                        return SocketError.Success;
                    }
                    else
                    {
                        m_rtpTcpReceiverByUri.TryGetValue(iceServer?._uri, out IceTcpReceiver rtpTcpReceiver);

                        // Socket.Connected reports the state as of the last I/O operation and stays true
                        // after the remote end closes the connection gracefully, so it cannot detect a half
                        // closed connection on its own. The receiver can: a zero byte receive on a stream
                        // socket is the end of stream.
                        //
                        // The connection cannot be recovered in place. A connected socket cannot be reused
                        // once disconnected (Socket.Connect throws InvalidOperationException after
                        // Socket.Disconnect regardless of the endpoint), and for a TURN server a new
                        // connection is a new 5-tuple, so the allocation is gone with the old one and would
                        // have to be re-established from scratch anyway. Reporting the failure is therefore
                        // the correct outcome: the caller records it against the ICE server, which takes that
                        // server out of the running and lets the checklist move to the next one. Without this
                        // the send below is issued into a dead connection and the failure is only noticed
                        // indirectly, once the retry and timeout heuristics happen to give up.
                        if (rtpTcpReceiver != null && rtpTcpReceiver.IsEndOfStream)
                        {
                            logger.LogWarning("SendOverTCP the connection to ICE server {Uri} was closed by the remote party.", iceServer?._uri);
                            return SocketError.NotConnected;
                        }

                        if (!sendSocket.Connected || !(sendSocket.RemoteEndPoint is IPEndPoint) || !equals(sendSocket.RemoteEndPoint as IPEndPoint, dstEndPoint))
                        {
                            if (sendSocket.Connected)
                            {
                                logger.LogDebug("SendOverTCP request disconnect.");
                                sendSocket.Disconnect(true);
                            }
                            sendSocket.Connect(dstEndPoint);

                            logger.LogDebug("SendOverTCP status: {Status} endpoint: {EndPoint}", sendSocket.Connected, dstEndPoint);
                        }

                        //Fix ReceiveFrom logic if any previous exception happens
                        if (rtpTcpReceiver != null && !rtpTcpReceiver.IsRunningReceive && !rtpTcpReceiver.IsClosed)
                        {
                            rtpTcpReceiver.BeginReceiveFrom();
                        }

                        // Not a BeginSendTo per message: nothing bounded those, so when the path stalled
                        // seconds of RTP built up in pending sends and the kernel's buffer, and arrived in a
                        // burst once it cleared.
                        var queue = GetTcpSendQueue(iceServer._uri, () => new TurnTcpSocketTarget(sendSocket));
                        if (!queue.Enqueue(buffer, isMedia) && queue.IsDisposed)
                        {
                            return SocketError.Disconnecting;
                        }
                        return SocketError.Success;
                    }
                }
                catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
                {
                    return SocketError.Disconnecting;
                }
                catch (SocketException sockExcp)
                {
                    return sockExcp.SocketErrorCode;
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception RTPIceChannel.SendOverTCP. {ErrorMessage}", excp.Message);
                    return SocketError.Fault;
                }
            }
        }

        /// <summary>
        /// Gets the send queue for the connection to a TURN or STUN server, making it on the first send.
        /// </summary>
        /// <param name="uri">The server's URI.</param>
        /// <param name="createTarget">Makes what the queue writes to, if the queue is new.</param>
        private TurnTcpSendQueue GetTcpSendQueue(STUNUri uri, Func<TurnTcpSendQueue.ITarget> createTarget)
        {
            lock (_tcpSendQueues)
            {
                if (!_tcpSendQueues.TryGetValue(uri, out var queue))
                {
                    queue = new TurnTcpSendQueue(uri.ToString(), createTarget(), TURN_TCP_MAX_MEDIA_DELAY, TURN_TCP_MAX_MEDIA_BYTES);
                    _tcpSendQueues.Add(uri, queue);
                }

                return queue;
            }
        }

        /// <summary>
        /// A TLS connection to a TURN or STUN server, written to through its SSL stream. The stream is
        /// looked up on each write, as a new one is made if the connection is made again.
        /// </summary>
        private sealed class TlsStreamTarget : TurnTcpSendQueue.ITarget
        {
            private readonly RtpIceChannel _channel;
            private readonly STUNUri _uri;
            private readonly Socket _socket;

            public TlsStreamTarget(RtpIceChannel channel, STUNUri uri, Socket socket)
            {
                _channel = channel;
                _uri = uri;
                _socket = socket;
            }

            public bool WaitWritable(int timeoutMilliseconds) => TurnTcpSocketTarget.WaitWritable(_socket, timeoutMilliseconds);

            public void Write(byte[] frame)
            {
                if (!_channel._tlsStreams.TryGetValue(_uri, out var sslStream))
                {
                    throw new SocketException((int)SocketError.NotConnected);
                }

                // SslStream.Write isn't thread safe, and a new connection's handshake is made under the
                // same lock.
                var writeLock = _channel._tlsWriteLocks.GetOrAdd(_uri, _ => new SemaphoreSlim(1, 1));
                writeLock.Wait();
                try
                {
                    sslStream.Write(frame, 0, frame.Length);
                }
                finally
                {
                    writeLock.Release();
                }
            }
        }

        /// <summary>
        /// The default check of the certificate a STUN or TURN server presents over TLS: it has to be
        /// valid for the host name in the server's URI and chain to a root this machine trusts. Anything
        /// less is refused, as RFC 8489 Section 6.2.2 requires of a client of STUN over TLS, and the
        /// connection isn't used.
        /// </summary>
        /// <param name="uri">The server's URI, for the log.</param>
        /// <param name="certificate">The certificate the server presented, for the log.</param>
        /// <param name="errors">What the TLS stack found wrong with the certificate.</param>
        /// <returns>True if the certificate has no errors.</returns>
        internal static bool IsIceServerCertificateValid(STUNUri uri, X509Certificate certificate, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None)
            {
                return true;
            }

            logger.LogWarning("The certificate {Subject} presented by ICE server {Uri} was refused: {SslPolicyErrors}. " +
                "An application that trusts it can accept it with RTCConfiguration.X_IceServerCertificateValidation.",
                certificate?.Subject, uri, errors);

            return false;
        }

        /// <summary>
        /// Reads framed STUN / TURN traffic off a TLS stream (TURNS / STUNS). STUN and TURN
        /// allocation messages share a 20-byte header where bytes 2-3 are the body length in
        /// big-endian; TURN channel-data messages instead use a 4-byte header in the
        /// 0x4000-0x7FFF channel-number range. We accumulate bytes until we have a full
        /// message and then dispatch it via OnRTPPacketReceived (inherited from RTPChannel).
        /// </summary>
        /// <remarks>
        /// Takes a Stream rather than the SslStream it is called with, and is internal rather than
        /// private, so the loop's drop-and-continue behaviour can be tested over a plain stream.
        /// Nothing in here needs TLS: the caller owns the handshake.
        /// </remarks>
        internal async Task StartTlsReadLoop(STUNUri uri, Stream sslStream, IPEndPoint remoteEndPoint)
        {
            byte[] receiveBuffer = new byte[4096];
            List<byte> streamBuffer = new List<byte>();

            logger.LogDebug("Starting TLS read loop for {Uri}", uri);

            try
            {
                while (!IsClosed && sslStream.CanRead)
                {
                    int bytesRead = await sslStream.ReadAsync(receiveBuffer, 0, receiveBuffer.Length).ConfigureAwait(false);

                    if (bytesRead == 0)
                    {
                        logger.LogWarning("TLS stream closed remotely for {Uri}", uri);
                        break;
                    }

                    streamBuffer.AddRange(new ArraySegment<byte>(receiveBuffer, 0, bytesRead));

                    // Process complete packets from the stream buffer
                    while (streamBuffer.Count >= 4) // Minimum header size
                    {
                        int bodyLength = (streamBuffer[2] << 8) | streamBuffer[3];
                        int totalPacketLength = 20 + bodyLength; // STUN/TURN header (20) + body
                        int packetLength = totalPacketLength;

                        // TURN Channel Data has a 4-byte header; channel range is 0x4000 -> 0x7FFF.
                        // Over TLS it's padded to a multiple of four bytes (RFC 8656 Section 12.5),
                        // and the padding isn't part of the message.
                        if (TurnChannelData.IsChannelData(streamBuffer[0]))
                        {
                            packetLength = TurnChannelData.HEADER_LENGTH + bodyLength;
                            totalPacketLength = packetLength + TurnChannelData.GetPadding(bodyLength);
                        }

                        if (streamBuffer.Count >= totalPacketLength)
                        {
                            byte[] packetBytes = streamBuffer.GetRange(0, packetLength).ToArray();
                            streamBuffer.RemoveRange(0, totalPacketLength);

                            // The framing above has already consumed exactly this packet's bytes, so one
                            // that can't be processed can be dropped without losing the stream position.
                            // Letting it unwind instead ended this loop for good: the catch below is the
                            // only handler, the finally drops the TLS stream, and nothing restarts a loop
                            // that was started fire and forget, so every relayed packet after it was lost
                            // and the media session went with it. Drop and continue, the way the other ICE
                            // receive loops do. See GHSA-6848-qmp4-652w.
                            try
                            {
                                OnRTPPacketReceived(null, 0, remoteEndPoint, packetBytes);
                            }
                            catch (Exception packetExcp)
                            {
                                logger.LogWarning(packetExcp, "RTPIceChannel dropped a packet received over TLS from {Uri} that could not be processed. {ErrorMessage}", uri, packetExcp.Message);
                            }
                        }
                        else
                        {
                            // Not enough data yet, wait for the next ReadAsync.
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsClosed)
                {
                    logger.LogError(ex, "TLS read loop exception for {Uri}: {Message}", uri, ex.Message);
                }
            }
            finally
            {
                _tlsStreams.TryRemove(uri, out _);
                _tlsWriteLocks.TryRemove(uri, out _);
            }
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
        /// Adds the authentication fields to a STUN request.
        /// </summary>
        /// <returns>The serialised STUN request.</returns>
        private byte[] GetAuthenticatedStunRequest(STUNMessage stunRequest, string username, byte[] realm, string password, byte[] nonce)
        {
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, nonce));
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, realm));
            stunRequest.AddUsernameAttribute(username);

            // See https://tools.ietf.org/html/rfc5389#section-15.4
            string key = $"{username}:{Encoding.UTF8.GetString(realm)}:{password}";
            var buffer = Encoding.UTF8.GetBytes(key);
            var md5Digest = new MD5Digest();
            var hash = new byte[md5Digest.GetDigestSize()];

            md5Digest.BlockUpdate(buffer, 0, buffer.Length);
            md5Digest.DoFinal(hash, 0);

            return stunRequest.ToByteBuffer(hash, true);
        }

        /// <summary>
        /// Sends a packet via a TURN relay server: in ChannelData once a channel is bound to the peer,
        /// which adds 4 bytes, otherwise in a Send indication, which adds 36 (RFC 8656 Sections 11 and 12).
        /// </summary>
        /// <param name="dstEndPoint">The peer destination end point.</param>
        /// <param name="buffer">The data to send to the peer.</param>
        /// <param name="relayEndPoint">The TURN server end point to send the relayed request to.</param>
        /// <param name="isMedia">True for RTP, which over TCP or TLS is dropped if it can't be sent in
        /// time. See <see cref="TURN_TCP_MAX_MEDIA_DELAY"/>.</param>
        /// <returns>The result of the send.</returns>
        private SocketError SendRelay(ProtocolType protocol, IPEndPoint dstEndPoint, byte[] buffer, IPEndPoint relayEndPoint, IceServer iceServer, bool isMedia = false)
        {
            bool isTcp = protocol == ProtocolType.Tcp;
            STUNMessage sendReq = null;
            byte[] request;

            var channel = GetUsableChannelBinding(iceServer, dstEndPoint);
            if (channel != null)
            {
                // Padded over TCP and TLS, which needs it to frame the next message; UDP doesn't
                // (RFC 8656 Section 12.5).
                request = TurnChannelData.Build(channel.ChannelNumber, buffer, isTcp);
            }
            else
            {
                sendReq = new STUNMessage(STUNMessageTypesEnum.SendIndication);
                sendReq.AddXORPeerAddressAttribute(dstEndPoint.Address, dstEndPoint.Port);
                sendReq.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, buffer));
                request = sendReq.ToByteBuffer(null, false);
            }

            var sendResult = isTcp ?
                SendOverTCP(iceServer, request, isMedia) :
                base.Send(RTPChannelSocketsEnum.RTP, relayEndPoint, request);

            if (sendResult != SocketError.Success)
            {
                logger.LogWarning("Error sending TURN relay request to TURN server at {RelayEndPoint}. {SendResult}.", relayEndPoint, sendResult);
            }
            else if (sendReq != null)
            {
                OnStunMessageSent?.Invoke(sendReq, relayEndPoint, true);
            }

            return sendResult;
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

        private async Task<IPAddress[]> ResolveMdnsName(RTCIceCandidate candidate)
        {
            if (MdnsGetAddresses != null)
            {
                if (MdnsResolve != null)
                {
                    logger.LogWarning("RTP ICE channel has both {PrimaryResolver} and {SecondaryResolver} set. Only {SelectedResolver} will be used.",
                        nameof(MdnsGetAddresses), nameof(MdnsResolve), nameof(MdnsGetAddresses));
                }
                return await MdnsGetAddresses(candidate.address).ConfigureAwait(false);
            }
            if (MdnsResolve != null)
            {
                var address = await MdnsResolve(candidate.address).ConfigureAwait(false);
                return address != null ? new IPAddress[] { address } : Array.Empty<IPAddress>();
            }


            // Default fallback: do an actual mDNS query via MdnsResolver.
            // Dns.GetHostAddressesAsync delegates to the OS resolver which on Windows
            // does not reliably handle .local lookups (depends on whether the OS-level
            // mDNS resolver is enabled, the multicast packet round-trips through the
            // firewall in time, etc.). Without a real mDNS query Chrome-published
            // .local candidates almost never resolve and ICE never gets to a
            // succeeded pair.
            IPAddress[] addresses;
            try
            {
                addresses = await MdnsResolver.ResolveAsync(candidate.address).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Error resolving mDNS hostname {Name}", candidate.address);
                return Array.Empty<IPAddress>();
            }

            if (addresses.Length == 0)
            {
                logger.LogWarning("RTP ICE channel mDNS resolver returned no answers for {CandidateAddress} within the timeout.", candidate.address);
                OnIceCandidateError?.Invoke(candidate, $"mDNS hostname {candidate.address} did not resolve within the query timeout.");
            }
            return addresses;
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
            var localCandidate = nominatedEntry?.LocalCandidate;
            var relayServer = localCandidate?.type == RTCIceCandidateType.relay ? localCandidate.IceServer : null;
            var remoteEndPoint = nominatedEntry?.RemoteCandidate?.DestinationEndPoint;

            if (relayServer != null && remoteEndPoint != null &&
                remoteEndPoint.Address.Equals(dstEndPoint.Address) &&
                remoteEndPoint.Port == dstEndPoint.Port)
            {
                // A TURN relay channel is being used to communicate with the remote peer.
                return SendRelay(relayServer.Protocol, dstEndPoint, buffer, relayServer.ServerEndPoint, relayServer, IsRtp(buffer));
            }
            else
            {
                return base.Send(sendOn, dstEndPoint, buffer);
            }
        }
    }
}
