//-----------------------------------------------------------------------------
// Filename: RTCPeerConnection.cs
//
// Description: Represents a WebRTC RTCPeerConnection.
//
// Specification Soup (as of 13 Jul 2020):
// - "Session Description Protocol (SDP) Offer/Answer procedures for
//   Interactive Connectivity Establishment(ICE)" [ed: specification for
//   including ICE candidates in SDP]:
//   https://tools.ietf.org/html/rfc8839
// - "Session Description Protocol (SDP) Offer/Answer Procedures For Stream
//   Control Transmission Protocol(SCTP) over Datagram Transport Layer
//   Security(DTLS) Transport." [ed: specification for negotiating
//   data channels in SDP, this defines the SDP "sctp-port" attribute] 
//   https://tools.ietf.org/html/rfc8841
// - "SDP-based Data Channel Negotiation" [ed: not currently implemented,
//   actually seems like a big pain to implement this given it can already
//   be done in-band on the SCTP connection]:
//   https://tools.ietf.org/html/rfc8864
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// Cam Newnham (camnewnham@gmail.com)
// George Hazboun (georgehazboun925@gmail.com)
//
// History:
// 04 Mar 2016	Aaron Clauson	Created.
// 25 Aug 2019  Aaron Clauson   Updated from video only to audio and video.
// 18 Jan 2020  Aaron Clauson   Combined WebRTCPeer and WebRTCSession.
// 16 Mar 2020  Aaron Clauson   Refactored to support RTCPeerConnection interface.
// 13 Jul 2020  Aaron Clauson   Added data channel support.
// 22 Mar 2021  Aaron Clauson   Refactored data channels logic for new SCTP
//                              implementation.
// 29 Mar 2022  Cam Newnham     Implemented RTCDataChannelInit
// 30 Nov 2026  George Hazboun  Applied DCEP OPEN reliability to peer opened channels.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;
using SIPSorcery.Sys;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using SIPSorcery.Net.SharpSRTP.DTLS;
using SIPSorcery.Net.SharpSRTP.DTLSSRTP;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Initialiser for the RTCSessionDescription instance.
    /// </summary>
    /// <remarks>
    /// As specified in https://www.w3.org/TR/webrtc/#rtcsessiondescription-class.
    /// </remarks>
    public class RTCSessionDescriptionInit
    {
        /// <summary>
        /// The type of the Session Description.
        /// </summary>
        public RTCSdpType type { get; set; }

        /// <summary>
        /// A string representation of the Session Description.
        /// </summary>
        public string sdp { get; set; }

        public string toJSON()
        {
            var builder = new StringBuilder(sdp != null ? sdp.Length + 64 : 64);

            var writer = new JsonObjectWriter(builder);
            writer.WriteString(nameof(type), ToJsonValue(type));

            if (sdp != null)
            {
                writer.WriteString(nameof(sdp), sdp);
            }

            writer.End();

            return builder.ToString();
        }

        public static bool TryParse(string json, out RTCSessionDescriptionInit init)
        {
            init = null;

            if (string.IsNullOrWhiteSpace(json) || !JsonObjectParser.TryCreate(json, out var parser))
            {
                return false;
            }

            var parsed = new RTCSessionDescriptionInit();

            while (parser.TryReadMember(out var name, out var kind, out var value))
            {
                if (JsonObjectParser.IsMember(name, nameof(type)))
                {
                    // A null leaves the type at its default. A value that is not a recognised
                    // type fails the parse rather than silently becoming an answer, which is
                    // the enum default. The type values themselves are case sensitive.
                    if (kind != JsonValueKind.Null)
                    {
                        if (!TryParseSdpType(kind, value, out var sdpType))
                        {
                            return false;
                        }

                        parsed.type = sdpType;
                    }
                }
                else if (JsonObjectParser.IsMember(name, nameof(sdp)))
                {
                    parsed.sdp = kind == JsonValueKind.String ? value.ToString() : null;
                }
            }

            if (parser.Failed)
            {
                return false;
            }

            init = parsed;

            // To qualify as parsed all required fields must be set.
            return init.sdp != null;
        }

        /// <summary>
        /// The session description type is exchanged as a string, not as the underlying
        /// integer, which is what a browser produces and expects.
        /// </summary>
        private static string ToJsonValue(RTCSdpType type)
        {
            switch (type)
            {
                case RTCSdpType.answer:
                    return "answer";
                case RTCSdpType.offer:
                    return "offer";
                case RTCSdpType.pranswer:
                    return "pranswer";
                case RTCSdpType.rollback:
                    return "rollback";
                default:
                    return type.ToString();
            }
        }

        /// <summary>
        /// Reads the session description type. A string is what a browser sends and what this
        /// library emits. A number is also accepted because a peer using a general purpose
        /// serialiser with default settings will serialise the enum as its underlying value.
        /// </summary>
        private static bool TryParseSdpType(JsonValueKind kind, ReadOnlySpan<char> value, out RTCSdpType type)
        {
            if (kind == JsonValueKind.Number)
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) &&
                    numeric >= (int)RTCSdpType.answer && numeric <= (int)RTCSdpType.rollback)
                {
                    type = (RTCSdpType)numeric;
                    return true;
                }

                type = default;
                return false;
            }

            if (kind != JsonValueKind.String)
            {
                type = default;
                return false;
            }

            switch (value)
            {
                case var _ when value.SequenceEqual("answer"):
                    type = RTCSdpType.answer;
                    return true;
                case var _ when value.SequenceEqual("offer"):
                    type = RTCSdpType.offer;
                    return true;
                case var _ when value.SequenceEqual("pranswer"):
                    type = RTCSdpType.pranswer;
                    return true;
                case var _ when value.SequenceEqual("rollback"):
                    type = RTCSdpType.rollback;
                    return true;
                default:
                    type = default;
                    return false;
            }
        }
    }

    /// <summary>
    /// Represents a WebRTC RTCPeerConnection.
    /// </summary>
    /// <remarks>
    /// Interface is defined in https://www.w3.org/TR/webrtc/#interface-definition.
    /// The Session Description offer/answer mechanisms are detailed in
    /// https://tools.ietf.org/html/rfc8829 "JavaScript Session Establishment Protocol (JSEP)".
    /// </remarks>
    public class RTCPeerConnection : RTPSession, IRTCPeerConnection
    {
        // SDP constants.
        //private new const string RTP_MEDIA_PROFILE = "RTP/SAVP";
        private const string RTP_MEDIA_NON_FEEDBACK_PROFILE = "UDP/TLS/RTP/SAVP";
        private const string RTP_MEDIA_FEEDBACK_PROFILE = "UDP/TLS/RTP/SAVPF";
        internal const string RTP_MEDIA_DATACHANNEL_DTLS_PROFILE = "DTLS/SCTP"; // Legacy.
        internal const string RTP_MEDIA_DATACHANNEL_UDPDTLS_PROFILE = "UDP/DTLS/SCTP";
        internal const string SDP_DATACHANNEL_FORMAT_ID = "webrtc-datachannel";
        internal const string RTCP_MUX_ATTRIBUTE = "a=rtcp-mux";    // Indicates the media announcement is using multiplexed RTCP.
        internal const string BUNDLE_ATTRIBUTE = "BUNDLE";
        internal const string ICE_OPTIONS = "ice2 trickle";          // Supported ICE options, space separated (RFC 8839 5.6).
        private const string NORMAL_CLOSE_REASON = "normal";
        internal const ushort SCTP_DEFAULT_PORT = 5000;

        /// <summary>
        /// The period to wait for the SCTP association to complete before giving up.
        /// In theory this should be very quick as the DTLS connection should already have been established
        /// and the SCTP logic only needs to send the small handshake messages to establish
        /// the association.
        /// </summary>
        private const int SCTP_ASSOCIATE_TIMEOUT_SECONDS = 2;

        private new readonly string RTP_MEDIA_PROFILE = RTP_MEDIA_NON_FEEDBACK_PROFILE;

        public string SessionID { get; private set; }
        public string SdpSessionID { get; private set; }
        public string LocalSdpSessionID { get; private set; }

        private RtpIceChannel _rtpIceChannel;

        private readonly RTCDataChannelCollection _dataChannels;
        public IReadOnlyCollection<RTCDataChannel> DataChannels => _dataChannels;

        private Org.BouncyCastle.Tls.Certificate _dtlsCertificate;
        private Org.BouncyCastle.Crypto.AsymmetricKeyParameter _dtlsPrivateKey;
        private BcTlsCrypto _crypto;

        /// <summary>
        /// The DTLS transport. Created as soon as the remote description resolves the DTLS role,
        /// which is well before ICE nominates a candidate pair, so that DTLS sent by the remote
        /// peer as soon as it has a valid pair can be buffered instead of dropped. Volatile
        /// because it is assigned on the signalling or ICE thread and read on the RTP receive
        /// thread.
        /// </summary>
        private volatile DtlsSrtpTransport _dtlsHandle;

        /// <summary>
        /// The lock protecting the creation of <seealso cref="_dtlsHandle"/>, which can be
        /// attempted from the signalling thread (setting the remote description) and the ICE
        /// thread (a candidate pair being nominated).
        /// </summary>
        private readonly object _dtlsHandleLock = new object();

        /// <summary>
        /// Set once the DTLS handshake has been started. The transport now exists before the
        /// handshake begins, so its presence no longer indicates the handshake is under way.
        /// </summary>
        private int _dtlsHandshakeStarted = 0;

        /// <summary>
        /// Set once the first offer or answer has decided whether the ICE agent is controlling.
        /// The role is kept from then on (RFC 8445 Sections 6.1.1 and 9).
        /// </summary>
        private bool _iceRoleDetermined = false;

        private Task _iceInitiateGatheringTask;
        private readonly TaskCompletionSource<bool> _iceCompletedGatheringTask = new();

        private Dictionary<string, int> _rtpExtensionsUsed; // < Uri, Id>

        /// <summary>The transceiver handed out for each media stream, so it's the same object each time.</summary>
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MediaStream, RTCRtpTransceiver> _transceivers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<MediaStream, RTCRtpTransceiver>();

        /// <summary>
        /// Local ICE candidates that have been supplied directly by the application.
        /// Useful for cases where the application may has extra information about the
        /// network set up such as 1:1 NATs as used by Azure and AWS.
        /// </summary>
        private List<RTCIceCandidate> _applicationIceCandidates = new List<RTCIceCandidate>();

        /// <summary>
        /// The DTLS setup role (RFC 4145 "a=setup"), despite the name: active is the DTLS client and
        /// passive the DTLS server. A remote description sets it, and it is kept once the DTLS
        /// transport is in place. An initial offer uses it, actpass unless set by the application,
        /// and later offers use actpass.
        /// </summary>
        public IceRolesEnum IceRole { get; set; } = IceRolesEnum.actpass;

        /// <summary>
        /// The DTLS fingerprint supplied by the remote peer in their SDP. Needs to be checked
        /// that the certificate supplied during the DTLS handshake matches.
        /// </summary>
        public RTCDtlsFingerprint RemotePeerDtlsFingerprint { get; private set; }

        public string DtlsCertificateSignatureAlgorithm { get; private set; } = string.Empty;

        public bool IsDtlsNegotiationComplete { get; private set; } = false;

        /// <summary>
        /// Whether we're the DTLS client (true) or server (false), or null until the DTLS transport is made.
        /// </summary>
        internal bool? IsDtlsClient => _dtlsHandle?.IsClient;

        private RTCSessionDescription _pendingLocalDescription;
        private RTCSessionDescription _currentLocalDescription;
        private RTCSessionDescription _pendingRemoteDescription;
        private RTCSessionDescription _currentRemoteDescription;

        /// <summary>
        /// Set when a remote offer has rolled our offer back, for the change to stable to be raised once the
        /// offer is applied, ahead of the change to have-remote-offer.
        /// </summary>
        private bool _isOfferRolledBackForRemoteOffer;

        /// <summary>
        /// The local description: the pending one while there is one, otherwise the current one (W3C WebRTC
        /// section 4.4.1).
        /// </summary>
        public RTCSessionDescription localDescription => _pendingLocalDescription ?? _currentLocalDescription;

        /// <summary>
        /// The remote description: the pending one while there is one, otherwise the current one (W3C WebRTC
        /// section 4.4.1).
        /// </summary>
        public RTCSessionDescription remoteDescription => _pendingRemoteDescription ?? _currentRemoteDescription;

        /// <summary>
        /// The local description of the last offer/answer exchange that completed, or null before one has.
        /// </summary>
        public RTCSessionDescription currentLocalDescription => _currentLocalDescription;

        /// <summary>
        /// Our offer or provisional answer while it's outstanding, otherwise null.
        /// </summary>
        public RTCSessionDescription pendingLocalDescription => _pendingLocalDescription;

        /// <summary>
        /// The remote description of the last offer/answer exchange that completed, or null before one has.
        /// </summary>
        public RTCSessionDescription currentRemoteDescription => _currentRemoteDescription;

        /// <summary>
        /// The remote offer or provisional answer while it's outstanding, otherwise null.
        /// </summary>
        public RTCSessionDescription pendingRemoteDescription => _pendingRemoteDescription;

        /// <summary>
        /// Where the offer/answer exchange is (RFC 9429 section 3.2): stable to start with and once an exchange
        /// completes, closed once the peer connection is.
        /// </summary>
        public RTCSignalingState signalingState { get; private set; } = RTCSignalingState.stable;

        public RTCIceGatheringState iceGatheringState
        {
            get
            {
                return _rtpIceChannel != null ? _rtpIceChannel.IceGatheringState : RTCIceGatheringState.@new;
            }
        }

        public RTCIceConnectionState iceConnectionState
        {
            get
            {
                return _rtpIceChannel != null ? _rtpIceChannel.IceConnectionState : RTCIceConnectionState.@new;
            }
        }

        public RTCPeerConnectionState connectionState { get; private set; } = RTCPeerConnectionState.@new;

        public bool canTrickleIceCandidates { get => true; }

        private RTCConfiguration _configuration;

        /// <summary>
        /// The fingerprint of the certificate being used to negotiate the DTLS handshake with the 
        /// remote peer.
        /// </summary>
        public RTCDtlsFingerprint DtlsCertificateFingerprint { get; private set; }

        /// <summary>
        /// The SCTP transport over which SCTP data is sent and received.
        /// </summary>
        /// <remarks>
        /// WebRTC API definition:
        /// https://www.w3.org/TR/webrtc/#attributes-15
        /// </remarks>
        public RTCSctpTransport sctp { get; private set; }

        /// <summary>
        /// Set while the remote description has an SCTP port of zero, which means there is to be no
        /// SCTP association (RFC 8841 Section 9.3).
        /// </summary>
        private bool _isRemoteSctpPortZero;

        /// <summary>
        /// Set while the remote description has application m-lines but no data channel that's taken: each
        /// is declined (port 0), on a transport we don't have, or, in a remote offer, rejected by our
        /// answer. There's no SCTP association then either.
        /// </summary>
        private bool _isRemoteDataChannelRejected;

        /// <summary>
        /// Set when DTLS connected while the remote SCTP port was zero, so the SCTP transport wasn't
        /// started. A later remote description with a non-zero port starts it.
        /// </summary>
        private bool _isSctpStartHeldBack;

        /// <summary>
        /// Set when a remote SCTP port of zero closed the SCTP association.
        /// </summary>
        private bool _isSctpClosedForZeroPort;

        private readonly object _sctpStartLock = new object();

        /// <summary>
        /// Informs the application that session negotiation needs to be done (i.e. a createOffer call 
        /// followed by setLocalDescription).
        /// </summary>
        public event Action onnegotiationneeded;

        private event Action<RTCIceCandidate> _onIceCandidate;
        /// <summary>
        /// A new ICE candidate is available for the Peer Connection.
        /// </summary>
        public event Action<RTCIceCandidate> onicecandidate
        {
            add
            {
                var notifyIce = _onIceCandidate == null && value != null;
                _onIceCandidate += value;
                if (notifyIce)
                {
                    foreach (var ice in _rtpIceChannel.Candidates)
                    {
                        _onIceCandidate?.Invoke(ice);
                    }
                }
            }
            remove
            {
                _onIceCandidate -= value;
            }
        }

        protected CancellationTokenSource _cancellationSource = new CancellationTokenSource();
        protected object _renegotiationLock = new object();
        protected volatile bool _requireRenegotiation = true;

        /// <summary>
        /// As <see cref="RTPSession.RequireRenegotiation"/>. Set in the stable signalling state, it raises
        /// <see cref="onnegotiationneeded"/> a moment later, so tracks added one after another need only one
        /// exchange. It's worked out again each time an exchange completes, so a track added during one, too late
        /// for its offer or answer, raises the event then (W3C WebRTC section 4.7.3).
        /// </summary>
        public override bool RequireRenegotiation
        {
            get
            {
                return _requireRenegotiation;
            }

            protected internal set
            {
                lock (_renegotiationLock)
                {
                    _requireRenegotiation = value;
                }

                //Remove NegotiationTask when state not stable
                if (!_requireRenegotiation || signalingState != RTCSignalingState.stable)
                {
                    CancelOnNegotiationNeededTask();
                }
                //Call Renegotiation Delayed (We need to wait as user can try add multiple tracks in sequence)
                else
                {
                    StartOnNegotiationNeededTask();
                }
            }
        }

        /// <summary>
        /// A failure occurred when gathering ICE candidates.
        /// </summary>
        public event Action<RTCIceCandidate, string> onicecandidateerror;

        /// <summary>
        /// The signaling state has changed. This state change is the result of either setLocalDescription or 
        /// setRemoteDescription being invoked.
        /// </summary>
        public event Action onsignalingstatechange;

        /// <summary>
        /// The remote party is sending a track on one of the peer connection's audio or video m-lines (W3C
        /// WebRTC section 5.7, RTCTrackEvent): raised by setRemoteDescription, after
        /// <see cref="onsignalingstatechange"/>, once for each transceiver the remote description has started
        /// sending to, in the order of their m-lines.
        /// </summary>
        /// <remarks>
        /// <para>A remote offer with a new m-line raises it before the answer is created: a handler can add a
        /// track of the same kind with addTrack, which takes the transceiver and sends on that m-line as well.
        /// Without one the answer is recvonly, and the media arrives on the transceiver's
        /// <see cref="RTCRtpTransceiver.Stream"/>.</para>
        /// <para>It's raised once while the remote party goes on sending, and again when it starts once more
        /// after a remote description in which it stopped (recvonly, inactive, or the m-line rejected), or a
        /// local answer of ours that stopped receiving (sendonly or inactive): the transceiver's
        /// [[FiredDirection]] in W3C WebRTC section 5.1.1, "process remote tracks".
        /// An exception from a handler is thrown from the setRemoteDescription call that raised it, once the
        /// description has been applied, and the events after it aren't raised.</para>
        /// </remarks>
        public event Action<RTCTrackEvent> ontrack;

        /// <summary>
        /// This Peer Connection's ICE connection state has changed.
        /// </summary>
        public event Action<RTCIceConnectionState> oniceconnectionstatechange;

        /// <summary>
        /// This Peer Connection's ICE gathering state has changed.
        /// </summary>
        public event Action<RTCIceGatheringState> onicegatheringstatechange;

        /// <summary>
        /// The state of the peer connection. A state of connected means the ICE checks have 
        /// succeeded and the DTLS handshake has completed. Once in the connected state it's
        /// suitable for media packets can be exchanged.
        /// </summary>
        public event Action<RTCPeerConnectionState> onconnectionstatechange;

        /// <summary>
        /// Fires when the DTLS transport changes state: connecting as the handshake starts (ICE has connected),
        /// then connected, failed or closed. The info says our role, the SRTP protection profile agreed, and why
        /// it failed: the handshake's error, its last alert, or both fingerprints when the remote certificate
        /// didn't match their SDP. <see cref="onconnectionstatechange"/> says failed for an ICE failure as well;
        /// this one is only DTLS's.
        /// </summary>
        public event Action<RTCDtlsTransportInfo> ondtlsstatechange;

        /// <summary>
        /// The DTLS transport's state, and what's known about it (see <see cref="ondtlsstatechange"/>).
        /// </summary>
        public RTCDtlsTransportInfo DtlsTransportInfo { get; private set; } = new RTCDtlsTransportInfo(RTCDtlsTransportState.@new, false);

        /// <summary>The DTLS transport's state.</summary>
        public RTCDtlsTransportState dtlsState => DtlsTransportInfo.State;

        private void SetDtlsState(DtlsSrtpTransport dtlsHandle, RTCDtlsTransportState state, string reason = null, string remoteFingerprint = null)
        {
            var info = new RTCDtlsTransportInfo(state,
                dtlsHandle?.IsClient ?? IceRole == IceRolesEnum.active,
                dtlsHandle?.SrtpProtectionProfileName,
                reason,
                dtlsHandle?.LastAlert,
                RemotePeerDtlsFingerprint?.ToString(),
                remoteFingerprint);
            DtlsTransportInfo = info;
            try
            {
                ondtlsstatechange?.Invoke(info);
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "Exception in an ondtlsstatechange handler. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// Fires when a new data channel is created by the remote peer.
        /// </summary>
        public event Action<RTCDataChannel> ondatachannel;

        private Func<IPEndPoint, IPEndPoint> _remoteEndpointTranslator;

        /// <summary>
        /// Optional hook to normalize the source endpoint of received traffic before it's
        /// compared against ICE candidates and the nominated pair. Used to reconcile the
        /// address an in-process TURN relay socket uses when sending to a local destination
        /// (a local interface IP) with the advertised relay address (typically a public IP
        /// in <c>XOR-RELAYED-ADDRESS</c>).
        ///
        /// The delegate receives the observed source endpoint and returns either a
        /// translated endpoint (when it recognizes the source as a known relay socket)
        /// or <c>null</c> / the input unchanged when no translation applies.
        ///
        /// Setting this property also propagates the value to the underlying
        /// <see cref="RtpIceChannel"/> so peer-reflexive candidate creation honours the
        /// same mapping. When unset, behaviour is identical to prior versions.
        /// </summary>
        public Func<IPEndPoint, IPEndPoint> RemoteEndpointTranslator
        {
            get => _remoteEndpointTranslator;
            set
            {
                _remoteEndpointTranslator = value;
                if (_rtpIceChannel != null)
                {
                    _rtpIceChannel.RemoteEndpointTranslator = value;
                }
            }
        }

        /// <summary>
        /// Constructor to create a new RTC peer connection instance.
        /// </summary>
        public RTCPeerConnection() :
            this(null)
        { }

        /// <summary>
        /// Constructor to create a new RTC peer connection instance.
        /// </summary>
        /// <param name="configuration">Optional.</param>
        public RTCPeerConnection(RTCConfiguration configuration, int bindPort = 0, PortRange portRange = null, Boolean videoAsPrimary = false) :
            base(true, true, true, configuration?.X_BindAddress, bindPort, portRange)
        {
            _crypto = new BcTlsCrypto();
            _dataChannels = new RTCDataChannelCollection(useEvenIds: () => _dtlsHandle.IsClient);

            if (_configuration != null &&
               _configuration.iceTransportPolicy == RTCIceTransportPolicy.relay &&
               _configuration.iceServers?.Count == 0)
            {
                throw new ApplicationException("RTCPeerConnection must have at least one ICE server specified for a relay only transport policy.");
            }

            if (configuration != null)
            {
                _configuration = configuration;

                //test turns:
                //_configuration.iceTransportPolicy = RTCIceTransportPolicy.relay;
                //_configuration.iceServers = _configuration.iceServers.Where(p => p.urls.StartsWith("turns")).ToList();

                if (!InitializeCertificates(configuration))
                {
                    logger.LogDebug("No DTLS certificate is provided in the configuration");
                }

                if (_configuration.X_UseRtpFeedbackProfile)
                {
                    RTP_MEDIA_PROFILE = RTP_MEDIA_FEEDBACK_PROFILE;
                }
            }
            else
            {
                _configuration = new RTCConfiguration();
            }

            if (_dtlsCertificate == null)
            {
                // No certificate was provided so create a new self signed one.
                (_dtlsCertificate, _dtlsPrivateKey) = DtlsUtils.CreateSelfSignedTlsCert(_crypto, useRsa: _configuration.X_UseRsaForDtlsCertificate);
            }

            DtlsCertificateFingerprint = DtlsUtils.Fingerprint(_dtlsCertificate);

            SessionID = Guid.NewGuid().ToString();
            LocalSdpSessionID = Crypto.GetRandomInt(5).ToString();

            // Request the underlying RTP session to create a single RTP channel that will
            // be used to multiplex all required media streams.
            addSingleTrack(videoAsPrimary);

            _rtpIceChannel = GetRtpChannel();

            // Propagate any translator that was set before the channel existed.
            if (_remoteEndpointTranslator != null)
            {
                _rtpIceChannel.RemoteEndpointTranslator = _remoteEndpointTranslator;
            }

            _rtpIceChannel.OnIceCandidate += (candidate) => _onIceCandidate?.Invoke(candidate);
            _rtpIceChannel.OnIceConnectionStateChange += IceConnectionStateChange;
            _rtpIceChannel.OnIceGatheringStateChange += (state) => onicegatheringstatechange?.Invoke(state);
            _rtpIceChannel.OnIceGatheringStateChange += (state) =>
            {
                if (state == RTCIceGatheringState.complete) { _iceCompletedGatheringTask.TrySetResult(true); }
            };
            _rtpIceChannel.OnIceCandidateError += (candidate, error) => onicecandidateerror?.Invoke(candidate, error);

            OnRtpClosed += Close;
            OnRtcpBye += Close;

            //Cancel Negotiation Task Event to Prevent Duplicated Calls
            onnegotiationneeded += CancelOnNegotiationNeededTask;

            sctp = new RTCSctpTransport(SCTP_DEFAULT_PORT, SCTP_DEFAULT_PORT, _rtpIceChannel.RTPPort);
            sctp.RTCSctpAssociation.SetRetransmissionTimeouts(
                _configuration.X_SctpRtoInitialMs, _configuration.X_SctpRtoMinimumMs, _configuration.X_SctpRtoMaximumMs);
            sctp.OnReceiveFailed += OnDtlsReceiveFailed;

            onnegotiationneeded?.Invoke();

            // This is the point the ICE session potentially starts contacting STUN and TURN servers.
            // This job was moved to a background thread as it was observed that interacting with the OS network
            // calls and/or initialising DNS was taking up to 600ms, see
            // https://github.com/sipsorcery-org/sipsorcery/issues/456.
            _iceInitiateGatheringTask = Task.Run(_rtpIceChannel.StartGathering);
        }

        private bool InitializeCertificates(RTCConfiguration configuration)
        {
            if (configuration.certificates2 == null || configuration.certificates2.Count == 0)
            {
                return false;
            }

            _dtlsCertificate = new Certificate(new[] { new BcTlsCertificate(_crypto, configuration.certificates2[0].Certificate.CertificateStructure) });
            _dtlsPrivateKey = configuration.certificates2[0].PrivateKey;

            return true;
        }

        /// <summary>
        /// Creates the DTLS transport if this peer connection does not have one yet.
        /// </summary>
        /// <remarks>
        /// The transport is deliberately created before it is needed. A remote peer may start its
        /// DTLS handshake as soon as it has a valid candidate pair (RFC 8445 section 12), which is
        /// a round trip or more before this end nominates one, and browsers do exactly that. The
        /// transport buffers anything written to it until the handshake reads it, so having it in
        /// place early means that opening flight is held rather than dropped, which otherwise
        /// costs a DTLS retransmission timeout on every connection.
        ///
        /// Creation is idempotent. A renegotiation must not swap out a transport that is carrying
        /// a live DTLS association, and the DTLS role cannot change for the lifetime of the
        /// connection.
        /// </remarks>
        private void CreateDtlsTransportIfRequired()
        {
            if (_dtlsHandle != null || IsClosed)
            {
                return;
            }

            lock (_dtlsHandleLock)
            {
                if (_dtlsHandle != null || IsClosed)
                {
                    return;
                }

                bool disableDtlsExtendedMasterSecret = _configuration != null && _configuration.X_DisableExtendedMasterSecretKey;
                bool useRsaForDtlsCertificate = _configuration != null && _configuration.X_UseRsaForDtlsCertificate;

                var dtlsHandle = new DtlsSrtpTransport(
                            IceRole == IceRolesEnum.active ?
                            new DtlsSrtpClient(_crypto, _dtlsCertificate, _dtlsPrivateKey, useRsaForDtlsCertificate ? SignatureAlgorithm.rsa : SignatureAlgorithm.ecdsa)
                            { ForceUseExtendedMasterSecret = !disableDtlsExtendedMasterSecret } :
                            new DtlsSrtpServer(_crypto, _dtlsCertificate, _dtlsPrivateKey, useRsaForDtlsCertificate ? SignatureAlgorithm.rsa : SignatureAlgorithm.ecdsa)
                            { ForceUseExtendedMasterSecret = !disableDtlsExtendedMasterSecret, ForceDisableMKI = true }
                            );

                dtlsHandle.OnAlert += OnDtlsAlert;

                // Published last so the RTP receive thread never sees a partly wired up transport.
                _dtlsHandle = dtlsHandle;

                logger.LogDebug("RTCPeerConnection DTLS transport created with role {IceRole}, DTLS arriving before the handshake starts will be buffered.", IceRole);
            }
        }

        /// <summary>
        /// Event handler for ICE connection state changes.
        /// </summary>
        /// <param name="iceState">The new ICE connection state.</param>
        private async void IceConnectionStateChange(RTCIceConnectionState iceState)
        {
            oniceconnectionstatechange?.Invoke(iceConnectionState);

            if (iceState == RTCIceConnectionState.connected && _rtpIceChannel.NominatedEntry != null)
            {
                // The transport is created when the remote description is set, so it being
                // non-null says nothing about whether the handshake has been started. Track that
                // separately, otherwise the first nomination would be mistaken for a re-connection
                // and the handshake would never run.
                if (Interlocked.Exchange(ref _dtlsHandshakeStarted, 1) == 1)
                {
                    if (base.PrimaryStream.DestinationEndPoint?.Address.Equals(_rtpIceChannel.NominatedEntry.RemoteCandidate.DestinationEndPoint.Address) == false ||
                        base.PrimaryStream.DestinationEndPoint?.Port != _rtpIceChannel.NominatedEntry.RemoteCandidate.DestinationEndPoint.Port)
                    {
                        // Already connected and this event is due to change in the nominated remote candidate.
                        var connectedEP = _rtpIceChannel.NominatedEntry.RemoteCandidate.DestinationEndPoint;

                        SetGlobalDestination(connectedEP, connectedEP);
                        logger.LogDebug("ICE changing connected remote end point to {connectedEP}.", connectedEP);
                    }

                    if (connectionState == RTCPeerConnectionState.disconnected ||
                        connectionState == RTCPeerConnectionState.failed)
                    {
                        // The ICE connection state change is due to a re-connection.
                        connectionState = RTCPeerConnectionState.connected;
                        onconnectionstatechange?.Invoke(connectionState);
                    }
                }
                else
                {
                    connectionState = RTCPeerConnectionState.connecting;
                    onconnectionstatechange?.Invoke(connectionState);

                    var connectedEP = _rtpIceChannel.NominatedEntry.RemoteCandidate.DestinationEndPoint;

                    SetGlobalDestination(connectedEP, connectedEP);
                    logger.LogDebug("ICE connected to remote end point {connectedEP}.", connectedEP);

                    // Normally a no-op, the transport was created when the remote description was
                    // set. It still has to be attempted here to cover a peer connection that
                    // reaches this point without one, for example an ICE only set up where no
                    // remote description was supplied.
                    CreateDtlsTransportIfRequired();

                    var dtlsHandle = _dtlsHandle;

                    if (dtlsHandle == null)
                    {
                        // Only reachable if the peer connection was closed while ICE was completing.
                        logger.LogDebug("RTCPeerConnection not starting a DTLS handshake, the peer connection has been closed.");
                        return;
                    }

                    logger.LogDebug("Starting DTLS handshake with role {IceRole}.", IceRole);
                    SetDtlsState(dtlsHandle, RTCDtlsTransportState.connecting);

                    try
                    {
                        // The handshake blocks its thread until it completes or times out (up to the
                        // DTLS handshake timeout, 20s by default), so it gets a dedicated thread rather
                        // than holding a thread pool worker for that long.
                        bool handshakeResult = await Task.Factory.StartNew(() => DoDtlsHandshake(dtlsHandle),
                            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);

                        connectionState = handshakeResult ? RTCPeerConnectionState.connected : connectionState = RTCPeerConnectionState.failed;
                        onconnectionstatechange?.Invoke(connectionState);

                        if (connectionState == RTCPeerConnectionState.connected)
                        {
                            await base.Start().ConfigureAwait(false);
                            await InitialiseSctpTransport().ConfigureAwait(false);
                        }
                    }
                    catch (Exception excp)
                    {
                        logger.LogWarning(excp, "RTCPeerConnection DTLS handshake failed. {ErrorMessage}", excp.Message);
                        if (dtlsState == RTCDtlsTransportState.connecting)
                        {
                            SetDtlsState(dtlsHandle, RTCDtlsTransportState.failed, excp.Message);
                        }

                        //connectionState = RTCPeerConnectionState.failed;
                        //onconnectionstatechange?.Invoke(connectionState);

                        Close("dtls handshake failed");
                    }
                }
            }

            if (iceConnectionState == RTCIceConnectionState.checking)
            {
                // Not sure about this correspondence between the ICE and peer connection states.
                // TODO: Double check spec.
                //connectionState = RTCPeerConnectionState.connecting;
                //onconnectionstatechange?.Invoke(connectionState);
            }
            else if (iceConnectionState == RTCIceConnectionState.disconnected)
            {
                if (connectionState == RTCPeerConnectionState.connected)
                {
                    connectionState = RTCPeerConnectionState.disconnected;
                    onconnectionstatechange?.Invoke(connectionState);
                }
                else
                {
                    connectionState = RTCPeerConnectionState.failed;
                    onconnectionstatechange?.Invoke(connectionState);
                }
            }
            else if (iceConnectionState == RTCIceConnectionState.failed)
            {
                connectionState = RTCPeerConnectionState.failed;
                onconnectionstatechange?.Invoke(connectionState);
            }
        }

        /// <summary>
        /// Creates a new RTP ICE channel (which manages the UDP socket sending and receiving RTP
        /// packets) for use with this session.
        /// </summary>
        /// <returns>A new RTPChannel instance.</returns>
        protected override RTPChannel CreateRtpChannel()
        {
            if (rtpSessionConfig.IsMediaMultiplexed)
            {
                if (MultiplexRtpChannel != null)
                {
                    return MultiplexRtpChannel;
                }
            }

            var rtpIceChannel = new RtpIceChannel(
            _configuration?.X_BindAddress,
            RTCIceComponent.rtp,
            _configuration?.iceServers,
            _configuration != null ? _configuration.iceTransportPolicy : RTCIceTransportPolicy.all,
            _configuration != null ? _configuration.X_ICEIncludeAllInterfaceAddresses : false,
            rtpSessionConfig.BindPort == 0 ? 0 : rtpSessionConfig.BindPort + m_rtpChannelsCount * 2,
            rtpSessionConfig.RtpPortRange,
            _configuration?.X_IceServerCertificateValidation);

            if (rtpSessionConfig.IsMediaMultiplexed)
            {
                MultiplexRtpChannel = rtpIceChannel;
            }

            rtpIceChannel.OnRTPDataReceived += OnRTPDataReceived;

            // Start the RTP, and if required the Control, socket receivers and the RTCP session.
            rtpIceChannel.Start();

            m_rtpChannelsCount++;

            return rtpIceChannel;
        }

        /// <summary>
        /// Sets the local SDP: an offer from createOffer, an answer or provisional answer from createAnswer, or
        /// a rollback of our outstanding offer.
        /// </summary>
        /// <remarks>
        /// As specified in https://www.w3.org/TR/webrtc/#dom-peerconnection-setlocaldescription. The type has to
        /// suit the signalling state (RFC 9429 section 5.6), and the SDP has to be the one last created. A
        /// description that fails changes nothing.
        /// </remarks>
        /// <param name="init">The description. An empty SDP stands for a new offer or answer, as the type says.
        /// Null stands for whichever of an offer or an answer the signalling state calls for.</param>
        /// <returns>OK, or why the description wasn't set: <see cref="SetDescriptionResultEnum.WrongSignalingState"/>,
        /// <see cref="SetDescriptionResultEnum.LocalDescriptionModified"/> or
        /// <see cref="SetDescriptionResultEnum.RemoteOfferRollbackNotSupported"/>.</returns>
        public Task<SetDescriptionResultEnum> setLocalDescription(RTCSessionDescriptionInit init)
        {
            return Task.FromResult(RecordDescription(true, GetLocalType(init),
                () => init?.type == RTCSdpType.rollback ? null : init?.sdp, () => SetLocalDescription(init)));
        }

        /// <summary>The type of a local description: as given, or the one the signalling state calls for.</summary>
        private RTCSdpType GetLocalType(RTCSessionDescriptionInit init) =>
            init?.type ??
                (signalingState == RTCSignalingState.have_remote_offer || signalingState == RTCSignalingState.have_local_pranswer
                    ? RTCSdpType.answer : RTCSdpType.offer);

        private SetDescriptionResultEnum SetLocalDescription(RTCSessionDescriptionInit init)
        {
            if (IsClosed || signalingState == RTCSignalingState.closed)
            {
                logger.LogWarning("The local description can't be set, the peer connection is closed.");
                return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, "The peer connection is closed.");
            }

            RTCSdpType type = GetLocalType(init);

            if (type == RTCSdpType.rollback)
            {
                return Rollback();
            }

            bool isOffer = type == RTCSdpType.offer;
            bool allowed = isOffer
                ? signalingState == RTCSignalingState.stable || signalingState == RTCSignalingState.have_local_offer
                : signalingState == RTCSignalingState.have_remote_offer || signalingState == RTCSignalingState.have_local_pranswer;

            if (!allowed)
            {
                logger.LogWarning("A local {Type} can't be set in signalling state {SignalingState} (RFC 9429 section 5.6).", type, signalingState);
                return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, $"A local {type} can't be set in signalling state {signalingState}.");
            }

            string sdp = init?.sdp;
            if (string.IsNullOrEmpty(sdp))
            {
                sdp = (isOffer ? createOffer() : createAnswer()).sdp;
                RecordDescriptionSdp(sdp);
            }
            else if (sdp != (isOffer ? _lastCreatedOffer : _lastCreatedAnswer)?.Sdp)
            {
                string method = isOffer ? nameof(createOffer) : nameof(createAnswer);
                logger.LogWarning("The local {Type} isn't the one last created by {Method}, and SDP can't be changed between the two (W3C WebRTC section 4.4.2).",
                    type, method);
                return DescriptionFailed(SetDescriptionResultEnum.LocalDescriptionModified, $"The {type} isn't the one last created by {method}.");
            }

            var description = new RTCSessionDescription { type = type, sdp = SDP.ParseSDPDescription(sdp) };
            var stateBefore = signalingState;

            ApplyCreatedDescription(isOffer ? _lastCreatedOffer : _lastCreatedAnswer);

            switch (type)
            {
                case RTCSdpType.offer:
                    SetInitialIceRole(true);
                    _pendingLocalDescription = description;
                    signalingState = RTCSignalingState.have_local_offer;
                    break;

                case RTCSdpType.pranswer:
                    _pendingLocalDescription = description;
                    signalingState = RTCSignalingState.have_local_pranswer;
                    break;

                default:
                    _currentLocalDescription = description;
                    _currentRemoteDescription = _pendingRemoteDescription ?? _currentRemoteDescription;
                    _pendingLocalDescription = null;
                    _pendingRemoteDescription = null;
                    ClearLastCreatedDescriptions();
                    signalingState = RTCSignalingState.stable;
                    break;
            }

            if (type != RTCSdpType.offer)
            {
                ProcessLocalAnswerTracks(description.sdp);
            }

            if (signalingState != stateBefore)
            {
                onsignalingstatechange?.Invoke();
            }

            if (signalingState == RTCSignalingState.stable)
            {
                UpdateForCompletedExchange();
            }

            return SetDescriptionResultEnum.OK;
        }

        /// <summary>
        /// Sets a SIP provisional response's answer, early media, as a provisional answer (RFC 9429 section
        /// 4.1.10.1): the final response's answer completes the exchange.
        /// </summary>
        internal override SetDescriptionResultEnum SetRemoteProvisionalAnswer(SDP sessionDescription)
            => RecordDescription(false, RTCSdpType.pranswer, () => SdpDescriptionRecorder.GetReceivedText(sessionDescription), () =>
            {
                if (sessionDescription == null)
                {
                    logger.LogWarning("The remote party's session description was empty.");
                    return SetDescriptionResultEnum.NoRemoteMedia;
                }

                return SetRemoteDescription(RTCSdpType.pranswer, sessionDescription);
            });

        /// <summary>
        /// Takes the provisional answer as the answer, for a SIP final response without SDP after early media.
        /// </summary>
        internal override SetDescriptionResultEnum ConfirmProvisionalAnswer()
        {
            if (signalingState == RTCSignalingState.have_remote_pranswer && _pendingRemoteDescription?.sdp != null)
            {
                var answer = _pendingRemoteDescription.sdp;
                return RecordDescription(false, RTCSdpType.answer, () => SdpDescriptionRecorder.GetReceivedText(answer), () => SetRemoteDescription(RTCSdpType.answer, answer));
            }

            return SetDescriptionResultEnum.OK;
        }

        /// <summary>
        /// Rolls our outstanding offer back once its SIP re-INVITE has failed (RFC 3261 section 14.1).
        /// </summary>
        internal override void RollbackLocalOffer()
        {
            if (signalingState == RTCSignalingState.have_local_offer)
            {
                RecordDescription(true, RTCSdpType.rollback, null, () => Rollback());
            }
        }

        /// <summary>
        /// Rolls our outstanding offer back, back to stable and the descriptions of the last exchange (RFC 9429
        /// section 5.7). Our offer isn't applied to anything until its answer is, so withdrawing it only clears
        /// it, and the ICE role it took if it was the first. A remote offer is applied when it's set, so isn't
        /// rolled back. Called for a rollback from either side, and for a remote offer while ours is outstanding.
        /// </summary>
        /// <param name="raiseEvent">False to leave raising the change of state to the caller.</param>
        private SetDescriptionResultEnum Rollback(bool raiseEvent = true)
        {
            if (signalingState == RTCSignalingState.have_local_offer)
            {
                _pendingLocalDescription = null;

                if (_currentLocalDescription == null && _currentRemoteDescription == null)
                {
                    // The initial offerer controls ICE (RFC 8445 section 6.1.1); with that offer withdrawn, the
                    // role goes to whichever offer is taken next.
                    _iceRoleDetermined = false;
                    _rtpIceChannel.IsController = false;
                }

                signalingState = RTCSignalingState.stable;
                if (raiseEvent)
                {
                    onsignalingstatechange?.Invoke();

                    // Back to the last exchange's descriptions, and what the withdrawn offer had needs
                    // another (W3C WebRTC section 4.7.3). Not for a remote offer, which follows at once.
                    UpdateForCompletedExchange();
                }
                return SetDescriptionResultEnum.OK;
            }
            else if (signalingState == RTCSignalingState.have_remote_offer)
            {
                logger.LogWarning("A rollback of the remote offer isn't supported: it has been applied. Answer it, or close the peer connection.");
                return SetDescriptionResultEnum.RemoteOfferRollbackNotSupported;
            }
            else
            {
                logger.LogWarning("A rollback can't be done in signalling state {SignalingState}, only with an offer outstanding.", signalingState);
                return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, $"A rollback can't be done in signalling state {signalingState}.");
            }
        }

        /// <summary>
        /// Descriptions are negotiated by WebRTC's rules (RFC 9429): see <see cref="RTPSession.SetRemoteDescription(SdpType, SDP)"/>.
        /// </summary>
        private protected override bool NegotiatesAsWebRtc => true;

        /// <summary>
        /// A remote offer waits for our answer in have-remote-offer, and after a provisional answer of ours to
        /// it (W3C WebRTC section 4.3.1).
        /// </summary>
        private protected override bool IsRemoteOfferPending =>
            signalingState == RTCSignalingState.have_remote_offer || signalingState == RTCSignalingState.have_local_pranswer;

        /// <summary>
        /// This set remote description overload is a convenience method for SIP/VoIP callers
        /// instead of WebRTC callers. The method signature better matches what the SIP
        /// user agent is expecting. The SDP is used as it is, not written out and parsed again.
        /// </summary>
        /// <param name="sdpType">Whether the remote SDP is an offer or answer.</param>
        /// <param name="sessionDescription">The SDP from the remote party.</param>
        /// <returns>The result of attempting to set the remote description.</returns>
        public override SetDescriptionResultEnum SetRemoteDescription(SdpType sdpType, SDP sessionDescription)
        {
            var type = sdpType == SdpType.answer ? RTCSdpType.answer : RTCSdpType.offer;

            return RecordDescription(false, type, () => SdpDescriptionRecorder.GetReceivedText(sessionDescription), () =>
            {
                if (sessionDescription == null)
                {
                    logger.LogWarning("The remote party's session description was empty.");
                    return SetDescriptionResultEnum.NoRemoteMedia;
                }

                return SetRemoteDescription(type, sessionDescription);
            });
        }

        /// <summary>
        /// Sets the remote party's offer, answer or provisional answer, or rolls back (W3C WebRTC section 4.4.2).
        /// </summary>
        /// <remarks>
        /// The whole description is checked before anything changes: against the signalling state (RFC 9429
        /// section 5.6), as SDP, an answer against our offer, the DTLS fingerprints and the data channel. One
        /// that fails returns why and changes nothing. A remote offer while ours is outstanding rolls ours back
        /// first (W3C WebRTC section 4.4.2). A rollback withdraws our outstanding offer; one of a remote offer
        /// returns <see cref="SetDescriptionResultEnum.RemoteOfferRollbackNotSupported"/>. Failures are results,
        /// not exceptions, since the SDP comes from the remote party: where the W3C API rejects its promise,
        /// this returns the reason.
        /// </remarks>
        /// <param name="init">The remote party's description, or a rollback, which has no SDP.</param>
        /// <returns><see cref="SetDescriptionResultEnum.OK"/>, or why the description couldn't be set.</returns>
        public SetDescriptionResultEnum setRemoteDescription(RTCSessionDescriptionInit init)
            => RecordDescription(false, init.type, () => init.type == RTCSdpType.rollback ? null : init.sdp, () => SetRemoteDescription(init));

        private SetDescriptionResultEnum SetRemoteDescription(RTCSessionDescriptionInit init)
        {
            // A rollback has no SDP (RFC 9429 section 4.1.10.2).
            if (init.type == RTCSdpType.rollback)
            {
                if (IsClosed || signalingState == RTCSignalingState.closed)
                {
                    logger.LogWarning("The remote description can't be set, the peer connection is closed.");
                    return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, "The peer connection is closed.");
                }

                return Rollback();
            }

            // The remote party's SDP failing to parse, or being empty, is a description that can't be used,
            // like any other this method returns a result for. Throwing would leave every application that
            // doesn't catch around this call open to whoever supplies the SDP.
            SDP remoteSdp;

            try
            {
                remoteSdp = SDP.ParseSDPDescription(init.sdp);
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "The remote party's session description could not be parsed. {ErrorMessage}", excp.Message);
                return DescriptionFailed(SetDescriptionResultEnum.Error, $"The SDP couldn't be parsed: {excp.Message}");
            }

            if (remoteSdp == null)
            {
                logger.LogWarning("The remote party's session description was empty.");
                return SetDescriptionResultEnum.NoRemoteMedia;
            }

            return SetRemoteDescription(init.type, remoteSdp);
        }

        /// <summary>
        /// The description being set, for <see cref="OnRemoteDescriptionApplied(SDP)"/>.
        /// </summary>
        private RTCSessionDescription _remoteDescriptionBeingSet;

        /// <summary>
        /// Sets <see cref="remoteDescription"/> and records the remote header extension IDs once the base
        /// session has applied the description, before it raises its event, so a handler can answer. A remote
        /// offer while ours is outstanding rolls ours back first (W3C WebRTC section 4.4.2).
        /// </summary>
        private protected override void OnRemoteDescriptionApplied(SDP sessionDescription)
        {
            var description = _remoteDescriptionBeingSet ??
                new RTCSessionDescription { type = RTCSdpType.offer, sdp = sessionDescription };

            switch (description.type)
            {
                case RTCSdpType.offer:
                    if (signalingState == RTCSignalingState.have_local_offer)
                    {
                        // The change of state is raised once the offer is applied: a handler that throws
                        // can't stop it half way.
                        logger.LogInformation("A remote offer arrived while ours was outstanding, ours is rolled back.");
                        Rollback(raiseEvent: false);
                        _isOfferRolledBackForRemoteOffer = true;
                    }
                    _pendingRemoteDescription = description;
                    break;

                case RTCSdpType.pranswer:
                    _pendingRemoteDescription = description;
                    break;

                default:
                    _currentRemoteDescription = description;
                    _currentLocalDescription = _pendingLocalDescription ?? _currentLocalDescription;
                    _pendingLocalDescription = null;
                    _pendingRemoteDescription = null;
                    break;
            }

            _rtpExtensionsUsed ??= new Dictionary<string, int>();
            foreach (var ann in sessionDescription.Media)
            {
                if ((ann.Media == SDPMediaTypesEnum.audio) || (ann.Media == SDPMediaTypesEnum.video))
                {
                    var extensions = ann.HeaderExtensions?.Values;
                    if (extensions != null)
                    {
                        foreach (var extension in extensions)
                        {
                            logger.LogDebug("[setRemoteDescription] - Extension:[{Id} - {Uri}]", extension.Id, extension.Uri);
                            _rtpExtensionsUsed[extension.Uri] = extension.Id;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Sets a parsed remote description. Every check comes first, and a description that fails one, or
        /// the negotiation, changes nothing (RFC 9429 section 5.9, RFC 3261 section 14.1).
        /// </summary>
        private SetDescriptionResultEnum SetRemoteDescription(RTCSdpType type, SDP remoteSdp)
        {
            SdpType sdpType = (type == RTCSdpType.offer) ? SdpType.offer : SdpType.answer;

            if (IsClosed || signalingState == RTCSignalingState.closed)
            {
                logger.LogWarning("The remote description can't be set, the peer connection is closed.");
                return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, "The peer connection is closed.");
            }

            // RFC 9429 section 5.6: an offer in stable or have-remote-offer, and in have-local-offer too, where
            // it rolls ours back (W3C WebRTC section 4.4.2); an answer or provisional answer to our offer.
            bool allowed = type == RTCSdpType.offer
                ? signalingState == RTCSignalingState.stable || signalingState == RTCSignalingState.have_remote_offer ||
                    signalingState == RTCSignalingState.have_local_offer
                : signalingState == RTCSignalingState.have_local_offer || signalingState == RTCSignalingState.have_remote_pranswer;

            if (type == RTCSdpType.rollback)
            {
                return Rollback();
            }
            else if (!allowed)
            {
                logger.LogWarning("A remote {Type} can't be set in signalling state {SignalingState} (RFC 9429 section 5.6).", type, signalingState);
                return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, $"A remote {type} can't be set in signalling state {signalingState}.");
            }

            // A description the parser couldn't read all of is rejected whole (RFC 9429 section 5.8).
            if (remoteSdp.Unreadable?.Count > 0)
            {
                string unreadable = string.Join(" ", remoteSdp.Unreadable);
                logger.LogWarning("The remote party's session description is rejected, part of it couldn't be read: {Unreadable}", unreadable);
                return DescriptionFailed(SetDescriptionResultEnum.MalformedDescription, unreadable);
            }

            // The remote DTLS fingerprint is checked before any session state is updated. Once the DTLS
            // handshake has completed the remote peer's certificate is pinned for the lifetime of the
            // connection. Changing the certificate requires a new DTLS handshake, and per RFC 8842 an ICE
            // restart to go with it, neither of which are currently supported. The offer is rejected
            // instead and it is left to the remote peer to decide whether to close the connection.
            var fingerprintResult = GetRemoteDtlsFingerprint(remoteSdp, out string remoteFingerprintAttribute);
            RTCDtlsFingerprint remoteFingerprint = null;

            if (fingerprintResult == SetDescriptionResultEnum.DtlsFingerprintMissing)
            {
                logger.LogWarning("The DTLS fingerprint was missing from the remote party's session description.");
                return SetDescriptionResultEnum.DtlsFingerprintMissing;
            }
            else if (fingerprintResult == SetDescriptionResultEnum.DtlsFingerprintConflict)
            {
                logger.LogWarning("The remote party's session description contained media announcements with different DTLS fingerprints. Remote description rejected.");
                return SetDescriptionResultEnum.DtlsFingerprintConflict;
            }
            else if (!RTCDtlsFingerprint.TryParse(remoteFingerprintAttribute.Trim().ToLower(), out remoteFingerprint, out bool isHashSupported))
            {
                if (isHashSupported)
                {
                    // RFC 8122 section 5: hex bytes separated by colons. SDP that isn't well formed is
                    // rejected (RFC 9429 section 5.8).
                    logger.LogWarning("The DTLS fingerprint {Fingerprint} isn't hex bytes. Remote description rejected.", remoteFingerprintAttribute.Trim());
                    return DescriptionFailed(SetDescriptionResultEnum.MalformedDescription, $"The DTLS fingerprint {remoteFingerprintAttribute.Trim()} isn't hex bytes.");
                }

                logger.LogWarning("The DTLS fingerprint was invalid or not supported.");
                return SetDescriptionResultEnum.DtlsFingerprintDigestNotSupported;
            }
            else if (IsDtlsNegotiationComplete && !IsRemoteDtlsFingerprintMatch(remoteFingerprint))
            {
                logger.LogWarning("The DTLS fingerprint in the remote party's session description did not match the certificate from the completed DTLS handshake, expected {ExpectedFingerprint}, actual {RemoteFingerprint}. Remote description rejected.",
                    RemotePeerDtlsFingerprint, remoteFingerprint);
                return SetDescriptionResultEnum.DtlsFingerprintChanged;
            }

            if (type == RTCSdpType.answer || type == RTCSdpType.pranswer)
            {
                // An answer has to match our offer, line for line (RFC 9429 sections 5.8.3 and 5.11): the pending
                // local description, in have-local-offer and have-remote-pranswer.
                var ourOffer = _pendingLocalDescription;
                if (ourOffer?.type == RTCSdpType.offer && ourOffer.sdp != null)
                {
                    var mismatch = SdpNegotiator.CheckAnswerMatchesOffer(ourOffer.sdp, remoteSdp, out var tolerated);
                    if (mismatch != null)
                    {
                        logger.LogWarning("The remote party's answer is rejected, it doesn't match our offer: {Mismatch}", mismatch);
                        return DescriptionFailed(SetDescriptionResultEnum.AnswerDoesNotMatchOffer, mismatch);
                    }

                    if (tolerated != null)
                    {
                        logger.LogWarning("The remote party's answer doesn't keep to our offer's protocol, accepted as the two differ only in RTCP feedback timing: {Difference}.", tolerated);
                    }
                }

                // An answer can't take a data channel on a transport we don't have. An offer's m-line like that
                // is rejected in our answer instead (WebRtcSdpProfile.GetDataChannel).
                var unsupported = remoteSdp.Media.FirstOrDefault(x => x.Media == SDPMediaTypesEnum.application &&
                    !WebRtcSdpProfile.IsDtlsDataChannel(x) && !SdpNegotiator.IsDeclined(x, remoteSdp, true));
                if (unsupported != null)
                {
                    logger.LogWarning("The remote party's answer has a data channel on {Transport}, which isn't supported. Remote description rejected.", unsupported.Transport);
                    return DescriptionFailed(SetDescriptionResultEnum.DataChannelTransportNotSupported, $"The answer has a data channel on {unsupported.Transport}.");
                }
            }

            SetDescriptionResultEnum setResult;
            _remoteDescriptionBeingSet = new RTCSessionDescription { type = type, sdp = remoteSdp };
            _isOfferRolledBackForRemoteOffer = false;
            try
            {
                setResult = SetRemoteDescriptionCore(sdpType, remoteSdp);
            }
            finally
            {
                _remoteDescriptionBeingSet = null;
            }

            if (setResult == SetDescriptionResultEnum.OK)
            {
                var trackEvents = ProcessRemoteTracks();

                // Offers made here always have the MID and transport-wide sequence number header extensions,
                // and answers have them when the offer did, so they're negotiated for each m= section that has
                // them in the remote description.
                foreach (var stream in AudioAndVideoStreams)
                {
                    stream.UpdateMidHeaderExtension();
                    stream.UpdateTransportWideCCHeaderExtension();
                }

                string remoteIceUser = remoteSdp.IceUfrag;
                string remoteIcePassword = remoteSdp.IcePwd;
                IceRolesEnum? remoteIceRole = remoteSdp.IceRole;

                foreach (var ann in remoteSdp.Media)
                {
                    if (remoteIceUser == null || remoteIcePassword == null || remoteIceRole == null)
                    {
                        remoteIceUser = remoteIceUser ?? ann.IceUfrag;
                        remoteIcePassword = remoteIcePassword ?? ann.IcePwd;
                        remoteIceRole = remoteIceRole ?? ann.IceRole;
                    }
                }

                SdpSessionID = remoteSdp.SessionId;

                SetInitialIceRole(remoteSdp.IceImplementation == IceImplementationEnum.lite || type != RTCSdpType.offer);

                NegotiateDtlsRole(type == RTCSdpType.offer ? RTCSdpType.offer : RTCSdpType.answer, remoteIceRole);

                // The DTLS role is now known, so the transport can be created. This is done before
                // the remote ICE credentials are set, which is the point connectivity checks can
                // start succeeding and therefore the earliest the remote peer can begin its DTLS
                // handshake. On a renegotiation the existing transport is kept.
                CreateDtlsTransportIfRequired();

                if (remoteIceUser != null && remoteIcePassword != null)
                {
                    if (type == RTCSdpType.offer && IsIceRestart(remoteIceUser, remoteIcePassword))
                    {
                        // New ICE credentials in an offer are the remote peer starting an ICE restart
                        // (RFC 9429 Section 5.10). The answer has to carry new credentials of its own
                        // (RFC 8445 Section 9, RFC 8839 Section 4.4.2.1), so the ICE agent restarts
                        // before it is created. Media goes on over the pair in use until the restart
                        // nominates a new one, and the DTLS association is kept.
                        logger.LogDebug("RTCPeerConnection remote offer has new ICE credentials, restarting ICE.");
                        _rtpIceChannel.Restart();
                    }

                    // An answer with new credentials restarts the checks in the ICE agent.
                    _rtpIceChannel.SetRemoteCredentials(remoteIceUser, remoteIcePassword);
                }

                RemotePeerDtlsFingerprint = remoteFingerprint;

                // All browsers seem to have gone to trickling ICE candidates now but just
                // in case one or more are given we can start the STUN dance immediately.
                // The same candidate can be on more than one m= section (all of them bundled on the
                // one transport, as SIPSorcery's own offers have it), so each is added once.
                var remoteCandidatesAdded = new HashSet<string>(StringComparer.Ordinal);
                void addRemoteSdpCandidate(string iceCandidate)
                {
                    if (remoteCandidatesAdded.Add(iceCandidate?.Trim() ?? string.Empty))
                    {
                        AddRemoteIceCandidate(new RTCIceCandidateInit { candidate = iceCandidate }, true);
                    }
                }

                if (remoteSdp.IceCandidates != null)
                {
                    foreach (var iceCandidate in remoteSdp.IceCandidates)
                    {
                        addRemoteSdpCandidate(iceCandidate);
                    }
                }

                ResetRemoteSDPSsrcAttributes();
                foreach (var media in remoteSdp.Media)
                {
                    if (media.IceCandidates != null)
                    {
                        foreach (var iceCandidate in media.IceCandidates)
                        {
                            addRemoteSdpCandidate(iceCandidate);
                        }
                    }

                    AddRemoteSDPSsrcAttributes(media.Media, media.SsrcAttributes);
                }

                if (remoteSdp.Media.FirstOrDefault()?.IceEndOfCandidates == true)
                {
                    // RFC 9429 Section 5.10: the remote peer has no candidates beyond those in the
                    // description. The first m= section is the transport that is used, as for
                    // trickled end-of-candidates indications.
                    logger.LogDebug("Remote description has an end-of-candidates indication.");
                    _rtpIceChannel.SetRemoteEndOfCandidates(null);
                }

                LogRemoteSDPSsrcAttributes();

                UpdateSctpTransportFromRemoteDescription();

                if (_isOfferRolledBackForRemoteOffer)
                {
                    // Our offer's rollback, to stable (W3C WebRTC section 4.4.2).
                    _isOfferRolledBackForRemoteOffer = false;
                    onsignalingstatechange?.Invoke();
                }

                var stateBefore = signalingState;
                signalingState = type == RTCSdpType.offer ? RTCSignalingState.have_remote_offer
                    : type == RTCSdpType.pranswer ? RTCSignalingState.have_remote_pranswer
                    : RTCSignalingState.stable;

                if (signalingState != stateBefore)
                {
                    onsignalingstatechange?.Invoke();
                }

                // Trigger the ICE candidate events for any non-host candidates, host candidates are always included in the
                // SDP offer/answer. The reason for the trigger is that ICE candidates cannot be sent to the remote peer
                // until it is ready to receive them which is indicated by the remote offer being received.
                foreach (var nonHostCand in _rtpIceChannel.Candidates.Where(x => x.type != RTCIceCandidateType.host))
                {
                    _onIceCandidate?.Invoke(nonHostCand);
                }

                try
                {
                    // After the change of signalling state (W3C WebRTC section 4.4.1.4, "set the session
                    // description").
                    foreach (var trackEvent in trackEvents)
                    {
                        ontrack?.Invoke(trackEvent);
                    }
                }
                finally
                {
                    // Last, so that an exception starting the SCTP association for waiting data channels skips
                    // nothing, nor does one from a track event handler skip this.
                    if (signalingState == RTCSignalingState.stable)
                    {
                        UpdateForCompletedExchange();
                    }
                }
            }

            return setResult;
        }

        /// <summary>
        /// The transceiver for an audio or video stream. The same stream gives the same object each time.
        /// </summary>
        private RTCRtpTransceiver GetTransceiver(MediaStream stream) =>
            _transceivers.GetValue(stream, x => new RTCRtpTransceiver(x));

        /// <summary>
        /// The streams that can have a transceiver, in the order they were added. WebRTC has no RTP text.
        /// </summary>
        private IEnumerable<MediaStream> AudioAndVideoStreams =>
            MediaStreams.Where(x => x.MediaType != SDPMediaTypesEnum.text);

        /// <summary>
        /// The track events a remote description that has been applied raises (W3C WebRTC section 5.1.1, "process
        /// remote tracks"): one for each audio or video m-line the remote party sends on, that isn't rejected,
        /// whose transceiver it wasn't already sending to. Each transceiver the description has an m-line for
        /// records whether the remote party sends to it now ([[FiredDirection]]).
        /// </summary>
        private List<RTCTrackEvent> ProcessRemoteTracks()
        {
            var trackEvents = new List<RTCTrackEvent>();

            foreach (var stream in AudioAndVideoStreams.Where(x => x.RemoteTrack != null))
            {
                var transceiver = GetTransceiver(stream);
                var remoteStatus = stream.RemoteTrack.StreamStatus;
                bool receiving = !stream.RejectedInAnswer &&
                    (remoteStatus == MediaStreamStatusEnum.SendRecv || remoteStatus == MediaStreamStatusEnum.SendOnly);

                if (receiving && !transceiver.IsReceiveFired)
                {
                    trackEvents.Add(new RTCTrackEvent(stream.RemoteTrack, transceiver));
                }

                transceiver.IsReceiveFired = receiving;
            }

            return trackEvents;
        }

        /// <summary>
        /// Records, for each transceiver a local answer or provisional answer has an m-line for, whether it
        /// receives (W3C WebRTC section 4.4.1.4, "set the session description": the local answer's direction is
        /// the transceiver's [[FiredDirection]]). One the answer has sendonly, inactive or rejected raises
        /// <see cref="ontrack"/> again once a remote description sends to it.
        /// </summary>
        private void ProcessLocalAnswerTracks(SDP answer)
        {
            foreach (var announcement in answer.Media.Where(x => x.Media == SDPMediaTypesEnum.audio || x.Media == SDPMediaTypesEnum.video))
            {
                var stream = AudioAndVideoStreams.FirstOrDefault(x => x.MediaType == announcement.Media && x.MediaID != null && x.MediaID == announcement.MediaID);

                if (stream == null)
                {
                    continue;
                }

                var status = announcement.MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv;
                bool receiving = !SdpNegotiator.IsDeclined(announcement, answer, true) &&
                    (status == MediaStreamStatusEnum.SendRecv || status == MediaStreamStatusEnum.RecvOnly);

                GetTransceiver(stream).IsReceiveFired = receiving;
            }
        }

        /// <summary>
        /// Sets whether the ICE agent is controlling, the first time a description says so: a local
        /// offer, a remote answer, or a remote ICE lite agent make it controlling. The roles are set
        /// by the initial offer/answer exchange (RFC 8445 Section 6.1.1) and kept through later ones,
        /// ICE restarts included (RFC 8445 Section 9). The remote peer keeps its role as well, so an
        /// answerer that later made an offer, and became controlling, left both ends controlling.
        /// A remote peer that does determine the roles again in a restart, as libwebrtc does by
        /// default, can claim this end's role: the ICE agent repairs that role conflict with the
        /// tiebreakers (RFC 8445 Section 7.3.1.1).
        /// </summary>
        /// <param name="isControlling">Whether the description makes the ICE agent controlling.</param>
        private void SetInitialIceRole(bool isControlling)
        {
            if (!_iceRoleDetermined)
            {
                _iceRoleDetermined = true;

                if (isControlling)
                {
                    _rtpIceChannel.IsController = true;
                }
            }
        }

        /// <summary>
        /// Sets the DTLS role (<see cref="IceRole"/>) from the setup role of a remote description
        /// (RFC 4145 Section 4.1, RFC 5763 Section 5).
        /// </summary>
        /// <remarks>
        /// Once the DTLS transport is in place its roles are kept. Changing them takes a new DTLS
        /// association (RFC 8842 Section 3.1), and this end keeps one association for the life of the
        /// peer connection, as browsers do. A remote offer used to make this end the DTLS client every
        /// time, so a re-offer from a peer that had answered this end's first offer as the client got
        /// an answer reversing the roles.
        /// </remarks>
        /// <param name="type">Whether the remote description is an offer or an answer.</param>
        /// <param name="remoteRole">The setup role in the remote description, null if it has none.</param>
        private void NegotiateDtlsRole(RTCSdpType type, IceRolesEnum? remoteRole)
        {
            var dtlsHandle = _dtlsHandle;

            if (dtlsHandle != null)
            {
                var role = dtlsHandle.IsClient ? IceRolesEnum.active : IceRolesEnum.passive;

                if (remoteRole == role)
                {
                    logger.LogWarning("RTCPeerConnection remote {Type} has setup:{RemoteRole}, which would reverse the DTLS roles. The DTLS association is kept with this end as {Role}.", type, remoteRole, role);
                }

                IceRole = role;
            }
            else if (type == RTCSdpType.answer)
            {
                // A missing setup attribute defaults to active (RFC 4145 Section 4.1).
                IceRole = remoteRole == IceRolesEnum.passive ? IceRolesEnum.active : IceRolesEnum.passive;
            }
            else
            {
                // For actpass this end takes the client role, which RFC 5763 Section 5 recommends, as
                // the handshake can then start without waiting for the answer to reach the offerer.
                // An offer of active leaves this end the server.
                IceRole = remoteRole == IceRolesEnum.active ? IceRolesEnum.passive : IceRolesEnum.active;
            }
        }

        /// <summary>
        /// The DTLS setup role for an offer. Once the DTLS transport is in place an offer keeps its
        /// association, so it is actpass (RFC 8842 Section 5.5) and the answer keeps the roles (see
        /// <see cref="NegotiateDtlsRole"/>). Before that it is <see cref="IceRole"/>, which is actpass
        /// unless the application has set it.
        /// </summary>
        private IceRolesEnum OfferDtlsRole => _dtlsHandle != null ? IceRolesEnum.actpass : IceRole;

        /// <summary>
        /// Whether ICE credentials from a remote description differ from the ones already set, which
        /// signals an ICE restart (RFC 9429 Section 5.10). Either value changing counts.
        /// </summary>
        private bool IsIceRestart(string remoteIceUser, string remoteIcePassword) =>
            _rtpIceChannel.RemoteIceUser != null &&
            (remoteIceUser != _rtpIceChannel.RemoteIceUser || remoteIcePassword != _rtpIceChannel.RemoteIcePassword);

        /// <summary>
        /// Gets the DTLS fingerprint attribute from a remote session description. The session level
        /// attribute is used if present with the media announcements used as a fallback.
        /// </summary>
        /// <remarks>
        /// A single DTLS association is used for the whole session so every fingerprint in the session
        /// description has to agree. A media announcement asking for a different certificate cannot be
        /// honoured and is rejected rather than silently discarded. Announcements with a port of zero are
        /// ignored, they have been rejected by the remote party and have no DTLS association of their own.
        /// </remarks>
        /// <param name="remoteSdp">The remote session description to extract the fingerprint from.</param>
        /// <param name="fingerprint">If successful the fingerprint attribute that applies to the session.</param>
        /// <returns>OK if a single fingerprint was found, otherwise the reason it could not be used.</returns>
        private static SetDescriptionResultEnum GetRemoteDtlsFingerprint(SDP remoteSdp, out string fingerprint)
        {
            fingerprint = !string.IsNullOrWhiteSpace(remoteSdp.DtlsFingerprint) ? remoteSdp.DtlsFingerprint : null;

            foreach (var ann in remoteSdp.Media)
            {
                // A port of zero indicates the media announcement has been rejected.
                if (string.IsNullOrWhiteSpace(ann.DtlsFingerprint) || ann.Port == 0)
                {
                    continue;
                }
                else if (fingerprint == null)
                {
                    fingerprint = ann.DtlsFingerprint;
                }
                else if (!string.Equals(fingerprint.Trim(), ann.DtlsFingerprint.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return SetDescriptionResultEnum.DtlsFingerprintConflict;
                }
            }

            return fingerprint == null ? SetDescriptionResultEnum.DtlsFingerprintMissing : SetDescriptionResultEnum.OK;
        }

        /// <summary>
        /// Checks a fingerprint from a remote session description against the remote peer's certificate
        /// from the completed DTLS handshake. The fingerprint is recalculated from the certificate rather
        /// than compared against the previously supplied attribute so that a remote peer changing digest
        /// algorithm, without changing its certificate, is not treated as a certificate change.
        /// </summary>
        /// <param name="fingerprint">The fingerprint from the remote session description.</param>
        /// <returns>True if the fingerprint matches the remote peer's certificate. False if not.</returns>
        private bool IsRemoteDtlsFingerprintMatch(RTCDtlsFingerprint fingerprint)
        {
            var remoteCertificate = _dtlsHandle?.GetRemoteCertificate();

            if (remoteCertificate == null || remoteCertificate.IsEmpty)
            {
                // No verified certificate is available to compare against so fall back to the
                // fingerprint that was pinned when the remote description was last set.
                return RemotePeerDtlsFingerprint == null ||
                    string.Equals(RemotePeerDtlsFingerprint.value, fingerprint.value, StringComparison.OrdinalIgnoreCase);
            }

            var certificateFingerprint = DtlsUtils.Fingerprint(fingerprint.algorithm, remoteCertificate.GetCertificateAt(0));

            return string.Equals(certificateFingerprint.value, fingerprint.value, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Close the session including the underlying RTP session and channels.
        /// </summary>
        /// <param name="reason">An optional descriptive reason for the closure.</param>
        public override void Close(string reason)
        {
            if (!IsClosed)
            {
                logger.LogDebug("Peer connection closed with reason {Reason}.", reason != null ? reason : "<none>");

                // Close all DataChannels
                if (DataChannels?.Count > 0)
                {
                    foreach (var dc in DataChannels)
                    {
                        dc?.close();
                    }
                }

                _rtpIceChannel?.Close();
                _dtlsHandle?.Close();

                // A transport that got going closes with the connection; one that failed stays failed.
                if (dtlsState == RTCDtlsTransportState.connecting || dtlsState == RTCDtlsTransportState.connected)
                {
                    SetDtlsState(_dtlsHandle, RTCDtlsTransportState.closed, reason, DtlsTransportInfo.RemoteFingerprint);
                }

                sctp?.Close();

                base.Close(reason); // Here Audio and/or Video Streams are closed

                // W3C WebRTC section 4.4.1.3: no signalingstatechange event for this one.
                signalingState = RTCSignalingState.closed;

                connectionState = RTCPeerConnectionState.closed;
                onconnectionstatechange?.Invoke(RTCPeerConnectionState.closed);
            }
        }

        /// <summary>
        /// Closes the connection with the default reason.
        /// </summary>
        public void close()
        {
            Close(NORMAL_CLOSE_REASON);
        }

        /// <summary>
        /// The logger for the BUNDLE payload type collision warning. It is the RTPSession logger
        /// unless a test replaces it for this instance.
        /// </summary>
        internal ILogger BundleWarningLogger { get; set; } = logger;

        /// <summary>
        /// Logs a warning for each RTP payload type that two media sections in the BUNDLE
        /// group use for different codec configurations. RFC 8843 section 9.1.1 allows a
        /// payload type to be reused across bundled media sections only when the codec
        /// configuration is identical (media type, encoding name, clock rate, channel count
        /// and format parameters). Otherwise the number is ambiguous for payload type
        /// demuxing. The SDP is still generated (peers that demux by SSRC accept it), but
        /// without a warning the collision stays invisible until media is misrouted (#1793).
        /// </summary>
        private void LogBundlePayloadTypeCollisions(IEnumerable<SDPMediaAnnouncement> bundledAnnouncements)
        {
            foreach (var collision in FindBundlePayloadTypeCollisions(bundledAnnouncements))
            {
                BundleWarningLogger.LogWarning(
                    "Payload type {PayloadID} is used for {FormatA} in m={MediaIDA} and for {FormatB} in m={MediaIDB}. Within a BUNDLE group a payload type can only be reused for an identical codec configuration (RFC 8843 section 9.1.1).",
                    collision.PayloadID, collision.FormatA, collision.MediaIDA, collision.FormatB, collision.MediaIDB);
            }
        }

        /// <summary>
        /// Finds the payload types that are used for different codec configurations by
        /// different media sections.
        /// </summary>
        internal static List<(int PayloadID, string MediaIDA, string FormatA, string MediaIDB, string FormatB)> FindBundlePayloadTypeCollisions(
            IEnumerable<SDPMediaAnnouncement> bundledAnnouncements)
        {
            var collisions = new List<(int PayloadID, string MediaIDA, string FormatA, string MediaIDB, string FormatB)>();
            var formatsById = new Dictionary<int, (string MediaID, SDPAudioVideoMediaFormat Format)>();

            foreach (var ann in bundledAnnouncements)
            {
                foreach (var format in ann.MediaFormats.Values)
                {
                    if (!formatsById.TryGetValue(format.ID, out var existing))
                    {
                        formatsById.Add(format.ID, (ann.MediaID, format));
                    }
                    else if (!IsSameCodecConfiguration(existing.Format, format))
                    {
                        collisions.Add((format.ID, existing.MediaID, DescribeFormat(existing.Format), ann.MediaID, DescribeFormat(format)));
                    }
                }
            }

            return collisions;
        }

        private static bool IsSameCodecConfiguration(SDPAudioVideoMediaFormat a, SDPAudioVideoMediaFormat b)
        {
            // SDP codec names are case-insensitive (RFC 4855 / RFC 8866), so a case-only
            // difference is the same format, not a collision.
            return a.Kind == b.Kind &&
                string.Equals(a.Name(), b.Name(), StringComparison.OrdinalIgnoreCase) &&
                a.ClockRate() == b.ClockRate() &&
                a.Channels() == b.Channels() &&
                NormaliseFmtp(a.Fmtp) == NormaliseFmtp(b.Fmtp);
        }

        /// <summary>
        /// The meaning of a=fmtp is specific to the format (RFC 8866 section 6.15). The formats
        /// used with WebRTC write it as a ';' separated list of name=value pairs, where the order
        /// of the pairs, the white space around them and the case of the names do not change
        /// the configuration, so those are ignored when comparing.
        /// </summary>
        private static string NormaliseFmtp(string fmtp)
        {
            if (string.IsNullOrWhiteSpace(fmtp))
            {
                return string.Empty;
            }

            var parameters = fmtp.Split(';')
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Select(x =>
                {
                    int eq = x.IndexOf('=');
                    return eq < 0 ? x.ToLowerInvariant() : x.Substring(0, eq).Trim().ToLowerInvariant() + "=" + x.Substring(eq + 1).Trim();
                })
                .OrderBy(x => x, StringComparer.Ordinal);

            return string.Join(";", parameters);
        }

        private static string DescribeFormat(SDPAudioVideoMediaFormat format)
        {
            var description = $"{format.Kind} {format.Name()}/{format.ClockRate()}";
            if (format.Channels() > 1)
            {
                description += $"/{format.Channels()}";
            }
            if (!string.IsNullOrEmpty(format.Fmtp))
            {
                description += $" ({format.Fmtp})";
            }
            return description;
        }

        /// <summary>
        /// Generates the SDP for an offer that can be made to a remote peer.
        /// </summary>
        /// <param name="options">Optional. If supplied the options will be used to apply additional
        /// controls over the generated offer SDP.</param>
        /// <remarks>
        /// As specified in https://www.w3.org/TR/webrtc/#dom-rtcpeerconnection-createoffer.
        /// Creating the offer changes nothing (RFC 9429 section 4.1.8): what it would change, such as a track's
        /// direction, its video FEC payload types or its header extension IDs, is kept with it and changed when
        /// the offer is set with setLocalDescription. Only the SDP version, which goes up when the SDP differs
        /// from the last one created, and the offer kept for setLocalDescription change.
        /// </remarks>
        public RTCSessionDescriptionInit createOffer(RTCOfferOptions options = null)
        {
            var created = DraftOffer(null, out var buildStreams);

            bool excludeIceCandidates = options != null && options.X_ExcludeIceCandidates;
            bool waitForIceGatheringToComplete = options != null && options.X_WaitForIceGatheringToComplete;

            var offerSdp = BuildSdp(SdpType.offer, buildStreams, created, excludeIceCandidates, waitForIceGatheringToComplete);

            RTCSessionDescriptionInit initDescription = new RTCSessionDescriptionInit
            {
                type = RTCSdpType.offer,
                sdp = offerSdp.ToString()
            };

            created.Sdp = initDescription.sdp;
            _lastCreatedOffer = created;
            return initDescription;
        }

        /// <summary>
        /// Makes the changes a created offer or answer keeps, once it's set as the local description, and keeps
        /// its RTP header extension IDs for the next one.
        /// </summary>
        private protected override void ApplyCreatedDescription(CreatedDescription created)
        {
            base.ApplyCreatedDescription(created);

            if (created.HeaderExtensionIds != null)
            {
                _rtpExtensionsUsed = created.HeaderExtensionIds;
            }
        }

        /// <summary>
        /// Convenience overload to suit SIP/VoIP callers: createOffer, with the offer as SDP. As with createOffer,
        /// creating it changes nothing: <see cref="SetLocalDescription(SdpType, SDP)"/> sets it as the local
        /// description.
        /// </summary>
        /// <param name="connectionAddress">Not used.</param>
        /// <returns>An SDP offer for the remote party.</returns>
        public override SDP CreateOffer(IPAddress connectionAddress)
        {
            var result = createOffer(null);

            if (result?.sdp != null)
            {
                var offer = SDP.ParseSDPDescription(result.sdp);
                _lastCreatedOffer.Description = offer;
                return offer;
            }

            return null;
        }

        /// <summary>
        /// Convenience overload to suit SIP/VoIP callers: createAnswer, with the answer as SDP. As with
        /// createAnswer, creating it changes nothing: <see cref="SetLocalDescription(SdpType, SDP)"/> sets it as
        /// the local description, which completes the exchange.
        /// </summary>
        /// <param name="connectionAddress">Not used.</param>
        /// <returns>An SDP payload to answer an offer from the remote party.</returns>
        public override SDP CreateAnswer(IPAddress connectionAddress)
        {
            var result = createAnswer(null);

            if (result?.sdp != null)
            {
                var answer = SDP.ParseSDPDescription(result.sdp);
                _lastCreatedAnswer.Description = answer;
                return answer;
            }

            return null;
        }

        /// <summary>
        /// Convenience overload to suit SIP/VoIP callers: setLocalDescription, with the offer or answer
        /// <see cref="CreateOffer(IPAddress)"/> or <see cref="CreateAnswer(IPAddress)"/> returned. What the
        /// application adds to it before sending it isn't part of the local description.
        /// </summary>
        /// <param name="sdpType">Whether it's an offer or an answer.</param>
        /// <param name="sessionDescription">The offer or answer last created.</param>
        /// <returns>OK, or why it wasn't set, as for setLocalDescription.</returns>
        public override SetDescriptionResultEnum SetLocalDescription(SdpType sdpType, SDP sessionDescription)
        {
            var type = sdpType == SdpType.offer ? RTCSdpType.offer : RTCSdpType.answer;

            return RecordDescription(true, type, () => sessionDescription?.ToString(), () =>
            {
                var created = GetLastCreated(sdpType, sessionDescription);

                return created == null
                    ? SetDescriptionResultEnum.LocalDescriptionModified
                    : SetLocalDescription(new RTCSessionDescriptionInit { type = type, sdp = created.Sdp });
            });
        }

        /// <summary>
        /// Creates an answer to an SDP offer from a remote peer.
        /// </summary>
        /// <remarks>
        /// As specified in https://www.w3.org/TR/webrtc/#dom-rtcpeerconnection-createanswer and
        /// https://tools.ietf.org/html/rfc3264#section-6.1.
        /// </remarks>
        /// <param name="options">Optional. If supplied the options will be used to apply additional
        /// controls over the generated answer SDP.</param>
        public RTCSessionDescriptionInit createAnswer(RTCAnswerOptions options = null)
        {
            if (remoteDescription == null)
            {
                throw new ApplicationException("The remote SDP must be set before an SDP answer can be created.");
            }
            else
            {
                var created = new CreatedDescription
                {
                    Type = SdpType.answer,
                    AnsweredDirections = new List<(MediaStream, MediaStreamStatusEnum)>(),
                };
                var buildStreams = new List<SdpBuildStream>();

                foreach (var (stream, track) in GetMediaStreamsForSdp())
                {
                    if (!ReferenceEquals(stream.LocalTrack, track))
                    {
                        created.NewTracks.Add((stream, track));
                    }

                    var buildStream = SdpBuildStream.TakeSnapshot(stream, track, 0);
                    buildStreams.Add(buildStream);

                    if (stream.RejectedInAnswer)
                    {
                        // A stream whose m-line the answer rejects stays inactive.
                        created.AnsweredDirections.Add((stream, MediaStreamStatusEnum.Inactive));
                        continue;
                    }

                    var status = track.StreamStatus;
                    var statusBeforeAnswer = track.StreamStatusBeforeAnswer;

                    // An m-line bundled onto another one's transport can have port 0 (bundle-only) or
                    // no address of its own, which leaves the track inactive: put it back. A track an
                    // earlier exchange left inactive has the direction the application last set (the
                    // transceiver's), or its default: one the application set inactive stays inactive.
                    if (status == MediaStreamStatusEnum.Inactive)
                    {
                        if (statusBeforeAnswer.HasValue)
                        {
                            status = statusBeforeAnswer.Value;
                            statusBeforeAnswer = null;
                        }
                        if (status == MediaStreamStatusEnum.Inactive)
                        {
                            status = track.ApplicationStreamStatus ?? track.DefaultStreamStatus;
                        }
                    }

                    // Then the offer's direction: a sendonly offer is answered recvonly, a recvonly
                    // offer sendonly and an inactive one inactive (RFC 3264 section 6.1, JSEP 5.3.1).
                    if (stream.RemoteTrack != null && remoteDescription.type == RTCSdpType.offer)
                    {
                        var narrowed = MediaStreamStatusType.GetAnswerMediaStreamStatus(stream.RemoteTrack.StreamStatus, status);
                        if (narrowed != status)
                        {
                            statusBeforeAnswer ??= status;
                            status = narrowed;
                        }
                    }

                    buildStream.StreamStatus = status;
                    AddDirection(created, stream, track, status, statusBeforeAnswer);
                    if (stream.RemoteTrack != null)
                    {
                        created.AnsweredDirections.Add((stream, status));
                    }

                    // Codec preferences set since the remote offer choose the answer's codecs from what it
                    // agreed (W3C WebRTC section 4.4.2).
                    var formats = GetAnswerFormats(stream, track);
                    if (formats != null)
                    {
                        buildStream.Formats = formats.Chosen.LocalFormats;
                        created.Formats.Add(formats);
                    }
                }

                bool excludeIceCandidates = options != null && options.X_ExcludeIceCandidates;
                bool waitForIceGatheringToComplete = options != null && options.X_WaitForIceGatheringToComplete;
                var answerSdp = BuildSdp(SdpType.answer, buildStreams, created, excludeIceCandidates, waitForIceGatheringToComplete);

                RTCSessionDescriptionInit initDescription = new RTCSessionDescriptionInit
                {
                    type = RTCSdpType.answer,
                    sdp = answerSdp.ToString()
                };

                created.Sdp = initDescription.sdp;
                _lastCreatedAnswer = created;
                return initDescription;
            }
        }

        /// <summary>
        /// For standard use this method should not need to be called. The remote peer's ICE
        /// user and password will be set when from the SDP. This method is provided for 
        /// diagnostics purposes.
        /// </summary>
        /// <param name="remoteIceUser">The remote peer's ICE user value.</param>
        /// <param name="remoteIcePassword">The remote peer's ICE password value.</param>
        public void SetRemoteCredentials(string remoteIceUser, string remoteIcePassword)
        {
            _rtpIceChannel.SetRemoteCredentials(remoteIceUser, remoteIcePassword);
        }

        /// <summary>
        /// Gets the RTP channel being used to send and receive data on this peer connection.
        /// Unlike the base RTP session peer connections only ever use a single RTP channel.
        /// Audio and video (and RTCP) are all multiplexed on the same channel.
        /// </summary>
        public RtpIceChannel GetRtpChannel()
        {
            return PrimaryStream.GetRTPChannel() as RtpIceChannel;
        }

        /// <summary>
        /// Builds an offer or answer (docs/sdp-negotiation-refactor.md, section 2.1), and keeps the RTP header
        /// extension IDs it chose with it, for setLocalDescription.
        /// </summary>
        /// <param name="mode">Whether it's an offer or an answer.</param>
        /// <param name="buildStreams">The media streams to add to the SDP description, as the SDP has them.</param>
        /// <param name="created">The created offer or answer, to keep the header extension IDs with.</param>
        /// <param name="excludeIceCandidates">If true it indicates the caller does not want ICE candidates added
        /// to the SDP.</param>
        /// <param name="waitForIceGatheringToComplete">If set to true the SDP generation will wait until the ICE gathering is complete
        /// before generating the SDP. This is a convenient way to get ICE candidates to be included in the SDP.</param>
        private SDP BuildSdp(SdpType mode, List<SdpBuildStream> buildStreams, CreatedDescription created, bool excludeIceCandidates, bool waitForIceGatheringToComplete)
        {
            WaitForIceGathering(waitForIceGatheringToComplete);

            // The default destination for the c= line and m= port: one of the candidates going in
            // the SDP, as RFC 8839 4.2.1.1 has it, or with none the placeholder 0.0.0.0 (or ::) and
            // port 9 that 4.2.5 allows for trickle ICE. All the m-lines are bundled on one ICE
            // transport, so they all share it. A peer that checks the default against the
            // candidates (pjsip) otherwise finds no match for the RTP component and, seeing an
            // a=rtcp line, expects a second (RTCP) component it has no candidates for.
            var defaultCandidate = excludeIceCandidates ? null : GetDefaultCandidate();
            IPAddress defaultAddress = IPAddress.Any;
            int defaultPort = SDP.IGNORE_RTP_PORT_NUMBER;
            if (defaultCandidate != null && IPAddress.TryParse(defaultCandidate.address, out var candidateAddress))
            {
                defaultAddress = candidateAddress;
                defaultPort = defaultCandidate.port;
            }
            List<string> iceCandidates = null;
            if (!excludeIceCandidates && _rtpIceChannel.Candidates?.Count > 0)
            {
                iceCandidates = _rtpIceChannel.Candidates.Select(x => x.ToString())
                    .Concat(_applicationIceCandidates.Select(x => x.ToString()))
                    .ToList();
            }

            var profile = new WebRtcSdpProfile
            {
                MediaProfile = RTP_MEDIA_PROFILE,
                DefaultAddress = defaultAddress,
                DefaultPort = defaultPort,
                IceUfrag = _rtpIceChannel.LocalIceUser,
                IcePwd = _rtpIceChannel.LocalIcePassword,
                // RFC 4145 Section 4.1: An SDP answer MUST use setup:active or setup:passive, never
                // setup:actpass.
                Role = mode == SdpType.offer ? OfferDtlsRole :
                    IceRole == IceRolesEnum.active ? IceRolesEnum.active : IceRolesEnum.passive,
                DtlsFingerprint = this.DtlsCertificateFingerprint.ToString(),
                IceCandidates = iceCandidates,
                EndOfCandidates = _rtpIceChannel.IceGatheringState == RTCIceGatheringState.complete,
                IncludeDataChannel = DataChannels.Count > 0 || (RemoteDescription?.Media.Any(x => x.Media == SDPMediaTypesEnum.application) ?? false),
                IsRemoteSctpPortZero = _isRemoteSctpPortZero,
            };

            var input = SdpBuildInput.TakeSnapshot(LocalSdpSessionID, RemoteDescription, buildStreams, _rtpExtensionsUsed);

            var build = mode == SdpType.offer ?
                SdpBuilder.BuildOffer(input, profile, logger) :
                SdpBuilder.BuildAnswer(input, remoteDescription.sdp, profile, logger);

            created.HeaderExtensions = build.HeaderExtensions;
            created.HeaderExtensionIds = build.HeaderExtensionIds;

            if (build.BundledMedia != null)
            {
                LogBundlePayloadTypeCollisions(build.BundledMedia);
            }

            SetSdpAnnouncementVersion(build.Sdp);

            return build.Sdp;
        }

        /// <summary>
        /// Waits for the ICE gathering of local addresses, so the SDP can have their candidates, and if asked
        /// for, for all of it.
        /// </summary>
        private void WaitForIceGathering(bool waitForIceGatheringToComplete)
        {
            // Make sure the ICE gathering of local IP addresses is complete.
            // This task should complete very quickly (<1s) but it is deemed very useful to wait
            // for it to complete as it allows local ICE candidates to be included in the SDP.
            // In theory it would be better to an async/await but that would result in a breaking
            // change to the API and for a one off (once per class instance not once per method call)
            // delay of a few hundred milliseconds it was decided not to break the API.
            using (var ct = new CancellationTokenSource(TimeSpan.FromMilliseconds(_configuration.X_GatherTimeoutMs)))
            {
                try
                {
                    _iceInitiateGatheringTask.Wait(ct.Token);
                }
                catch (OperationCanceledException)
                {
                    logger.LogWarning("ICE gathering timed out after {GatherTimeoutMs}ms", _configuration.X_GatherTimeoutMs);
                }
            }

            if (waitForIceGatheringToComplete)
            {
                using (var ct = new CancellationTokenSource(TimeSpan.FromMilliseconds(_configuration.X_GatherTimeoutMs)))
                {
                    try
                    {
                        // Wait with the token: a TURN server that never answers, or keeps refusing,
                        // must not hold up createOffer/createAnswer past X_GatherTimeoutMs.
                        _iceCompletedGatheringTask.Task.Wait(ct.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        logger.LogWarning("Waiting for ICE gathering to complete timed out after {GatherTimeoutMs}ms", _configuration.X_GatherTimeoutMs);
                    }
                }
            }
        }

        /// <summary>
        /// The candidate to use as the SDP's default destination (c= line and m= port): of the RTP
        /// component candidates that go in the SDP and have an IP address (not an mDNS name), the
        /// one most likely to work from anywhere, as RFC 8445 5.1.4 suggests: relayed, then server
        /// reflexive, then host, IPv4 before IPv6, then by priority. Null if there are none.
        /// </summary>
        private RTCIceCandidate GetDefaultCandidate()
        {
            var candidates = (_rtpIceChannel.Candidates ?? new List<RTCIceCandidate>()).Concat(_applicationIceCandidates);

            int typeRank(RTCIceCandidateType type) =>
                type == RTCIceCandidateType.relay ? 0 :
                type == RTCIceCandidateType.srflx ? 1 :
                type == RTCIceCandidateType.prflx ? 2 : 3;

            return candidates
                .Where(c => c != null && c.component == RTCIceComponent.rtp && IPAddress.TryParse(c.address, out _))
                .OrderBy(c => typeRank(c.type))
                .ThenBy(c => IPAddress.Parse(c.address).AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
                .ThenByDescending(c => c.priority)
                .FirstOrDefault();
        }

        /// <summary>
        /// From RFC5764: <![CDATA[
        ///             +----------------+
        ///             | 127 < B< 192  -+--> forward to RTP
        ///             |                |
        /// packet -->  |  19 < B< 64   -+--> forward to DTLS
        ///             |                |
        ///             |       B< 2    -+--> forward to STUN
        ///             +----------------+
        /// ]]>
        /// </summary>
        /// <paramref name="localPort">The local port on the RTP socket that received the packet.</paramref>
        /// <param name="remoteEP">The remote end point the packet was received from.</param>
        /// <param name="buffer">The data received.</param>
        private void OnRTPDataReceived(int localPort, IPEndPoint remoteEP, byte[] buffer)
        {
            //logger.LogDebug($"RTP channel received a packet from {remoteEP}, {buffer?.Length} bytes.");

            // By this point the RTP ICE channel has already processed any STUN packets which means 
            // it's only necessary to separate RTP/RTCP from DTLS.
            // Because DTLS packets can be fragmented and RTP/RTCP should never be, use the RTP/RTCP 
            // prefix to distinguish.

            if (buffer?.Length > 0)
            {
                // ICE source-address filter (issues #1559, #1731). Non-STUN packets are only
                // forwarded to DTLS / RTP if their source matches one of the known remote ICE
                // candidates (the remote SDP candidates plus peer-reflexive candidates discovered
                // via authenticated STUN). This blocks an off-path attacker who guesses the local
                // port from flooding DTLS ClientHello packets to interfere with a genuine handshake,
                // while still accepting media that legitimately arrives from a valid-but-not-yet-
                // nominated pair or an asymmetric path during ICE negotiation. STUN packets are
                // filtered out earlier in the RTP channel and aren't subject to this check (consent
                // freshness / ICE restart / new pair nomination still happen via the STUN path).
                if (!(_rtpIceChannel?.IsKnownRemoteEndPoint(remoteEP) ?? false))
                {
                    if (logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Debug))
                    {
                        logger.LogDebug(
                            "Dropped {ByteCount} byte non-STUN packet from {RemoteEndPoint}; source does not match any known ICE remote candidate (issues #1559, #1731).",
                            buffer.Length, remoteEP);
                    }
                    return;
                }

                try
                {
                    if (buffer?.Length > RTPHeader.MIN_HEADER_LEN && buffer[0] >= 128 && buffer[0] <= 191)
                    {
                        // RTP/RTCP packet.
                        base.OnReceive(localPort, remoteEP, buffer);
                    }
                    else
                    {
                        if (_dtlsHandle != null)
                        {
                            //logger.LogDebug($"DTLS transport received {buffer.Length} bytes from {AudioDestinationEndPoint}.");
                            _dtlsHandle.WriteToRecvStream(buffer);
                        }
                        else
                        {
                            logger.LogWarning("DTLS packet received {BufferLength} bytes from {RemoteEndPoint} but no DTLS transport available.", buffer.Length, remoteEP);
                        }
                    }
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception RTCPeerConnection.OnRTPDataReceived {ErrorMessage}", excp.Message);
                }
            }
        }

        /// <summary>
        /// Used to add a local ICE candidate. These are for candidates that the application may
        /// want to provide in addition to the ones that will be automatically determined. An
        /// example is when a machine is behind a 1:1 NAT and the application wants a host 
        /// candidate with the public IP address to be included.
        /// </summary>
        /// <param name="candidate">The ICE candidate to add.</param>
        /// <example>
        /// var natCandidate = new RTCIceCandidate(RTCIceProtocol.udp, natAddress, natPort, RTCIceCandidateType.host);
        /// pc.addLocalIceCandidate(natCandidate);
        /// </example>
        public void addLocalIceCandidate(RTCIceCandidate candidate)
        {
            candidate.usernameFragment = _rtpIceChannel.LocalIceUser;
            _applicationIceCandidates.Add(candidate);
        }

        /// <summary>
        /// Used to add remote ICE candidates to the peer connection's checklist.
        /// </summary>
        /// <param name="candidateInit">The remote ICE candidate to add. A null or empty candidate is an
        /// end-of-candidates indication (RFC 9429 Section 4.1.19), not an error. Candidates that arrive
        /// after it are ignored until an ICE restart (RFC 8838 Section 14).</param>
        public void addIceCandidate(RTCIceCandidateInit candidateInit)
        {
            AddRemoteIceCandidate(candidateInit, false);
        }

        /// <summary>
        /// Adds a remote ICE candidate, trickled or from a remote description, or records an
        /// end-of-candidates indication.
        /// </summary>
        /// <param name="candidateInit">The remote ICE candidate, or a null or empty one for
        /// end-of-candidates.</param>
        /// <param name="isFromDescription">Whether the candidate is from a remote description. Those
        /// are part of the description, so an end-of-candidates indication received ahead of it
        /// doesn't stop them being added. Ones repeated in a later description are already known.</param>
        private void AddRemoteIceCandidate(RTCIceCandidateInit candidateInit, bool isFromDescription)
        {
            if (_rtpIceChannel.IsPreviousRemoteIceUser(candidateInit?.usernameFragment))
            {
                // A candidate the remote peer gathered before an ICE restart that arrived after it. It
                // belongs to none of the current checks (W3C WebRTC addIceCandidate). An unknown
                // username fragment is let through: its remote description may still be on its way.
                logger.LogDebug("Remote ICE candidate ignored, its username fragment {UsernameFragment} is from before an ICE restart.",
                    candidateInit.usernameFragment);
                return;
            }

            if (string.IsNullOrWhiteSpace(candidateInit?.candidate))
            {
                if (candidateInit != null && candidateInit.sdpMLineIndex != 0)
                {
                    // Only the first m= section's transport is used, all media being bundled on it, so
                    // as with its candidates (RtpIceChannel.AddRemoteCandidate) another one's
                    // end-of-candidates is not this transport's.
                    logger.LogDebug("Remote ICE end-of-candidates indication for m= section {MLineIndex} ignored.", candidateInit.sdpMLineIndex);
                }
                else
                {
                    logger.LogDebug("Remote ICE end-of-candidates indication received.");
                    _rtpIceChannel.SetRemoteEndOfCandidates(candidateInit?.usernameFragment);
                }

                return;
            }

            if (!isFromDescription && _rtpIceChannel.RemoteEndOfCandidates)
            {
                // RFC 8838 Section 14: candidates received after an end-of-candidates indication are
                // ignored. An ICE restart allows new ones.
                logger.LogDebug("Remote ICE candidate ignored, it arrived after the end-of-candidates indication: {Candidate}.", candidateInit.candidate);
                return;
            }

            RTCIceCandidate candidate = new RTCIceCandidate(candidateInit);

            if (_rtpIceChannel.Component == candidate.component)
            {
                _rtpIceChannel.AddRemoteCandidate(candidate);
            }
            else
            {
                // Peers commonly also send candidates for a separate RTCP component. RTCP is multiplexed
                // with RTP on the one ICE session here, so ignoring them is correct and needs no action.
                logger.LogDebug("Remote ICE candidate not added as no available ICE session for component {Component}.", candidate.component);
            }
        }

        /// <summary>
        /// Restarts ICE: new local ICE credentials and candidates, and new connectivity checks
        /// (RFC 8445 Section 9). The next offer carries the new credentials, and the checks start
        /// when the answer to it is set. Media goes on over the pair in use meanwhile.
        /// </summary>
        public void restartIce()
        {
            _rtpIceChannel.Restart();
        }

        /// <summary>
        /// Gets the initial optional configuration settings this peer connection was created
        /// with.
        /// </summary>
        /// <returns>If available the initial configuration options.</returns>
        public RTCConfiguration getConfiguration()
        {
            return _configuration;
        }

        /// <summary>
        /// Not implemented. Configuration options cannot currently be changed once the peer
        /// connection has been initialised.
        /// </summary>
        public void setConfiguration(RTCConfiguration configuration = null)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Once the SDP exchange has been made the SCTP transport ports are known. A destination port
        /// that differs from the association's is applied to it, which only works before the association
        /// starts. The remote peer's maximum message size is also applied.
        /// </summary>
        /// <remarks>
        /// An SCTP port of zero means there is to be no SCTP association (RFC 8841 Sections 9.3, 10.3
        /// and 10.4): one that hasn't started isn't, and one that has is closed. A closed association
        /// isn't replaced by a later non-zero port, and nor is one whose remote port changes. The same
        /// goes for a description whose application m-lines are all declined or rejected
        /// (<see cref="WebRtcSdpProfile.GetDataChannel(SDP)"/>); one with none leaves SCTP as it was.
        /// </remarks>
        private void UpdateSctpTransportFromRemoteDescription()
        {
            // With no application m-line at all, SCTP is left as it was: listening, for the remote party.
            var sctpAnn = WebRtcSdpProfile.GetDataChannel(RemoteDescription);
            bool isRejected = sctpAnn == null && RemoteDescription.Media.Any(x => x.Media == SDPMediaTypesEnum.application);

            if (sctpAnn?.SctpPort == 0 || isRejected)
            {
                string reason = isRejected ? "no data channel m-line that's taken" : "an SCTP port of zero";

                lock (_sctpStartLock)
                {
                    _isRemoteSctpPortZero = !isRejected;
                    _isRemoteDataChannelRejected = isRejected;
                }

                if (sctp.IsStarted && !sctp.IsClosed)
                {
                    logger.LogInformation("The remote description has {Reason}, closing the SCTP association and its data channels.", reason);
                    _isSctpClosedForZeroPort = true;

                    foreach (var dataChannel in DataChannels)
                    {
                        dataChannel?.close();
                    }

                    // Not the whole transport: DTLS is still up, and has to be read.
                    sctp.CloseAssociation();
                }
                else
                {
                    logger.LogDebug("The remote description has {Reason}, no SCTP association will be established.", reason);
                }

                return;
            }

            bool startHeldBack;
            lock (_sctpStartLock)
            {
                _isRemoteSctpPortZero = false;
                _isRemoteDataChannelRejected = false;
                startHeldBack = _isSctpStartHeldBack;
                _isSctpStartHeldBack = false;
            }

            // A missing attribute is taken as the default port, for peers that leave it out.
            ushort destinationPort = sctpAnn?.SctpPort ?? SCTP_DEFAULT_PORT;

            if (destinationPort != sctp.RTCSctpAssociation.DestinationPort)
            {
                sctp.UpdateDestinationPort(destinationPort);
            }

            // RFC 8841 Section 6.1: data channel messages must not exceed the size the remote peer accepts.
            if (sctpAnn != null)
            {
                sctp.UpdateRemoteMaxMessageSize(sctpAnn.HasMaxMessageSizeAttribute, sctpAnn.MaxMessageSize);
            }

            if (startHeldBack)
            {
                logger.LogDebug("The remote description has a non-zero SCTP port, starting the SCTP transport.");
                _ = InitialiseSctpTransport();
            }
            else if (_isSctpClosedForZeroPort && sctpAnn != null)
            {
                logger.LogWarning("The remote description has a non-zero SCTP port, but the SCTP association was closed by an earlier port of zero and a new one isn't supported.");
            }
        }

        /// <summary>
        /// These internal function is used to call Renegotiation Event with delay as the user should call addTrack/removeTrack in sequence so we need a small delay to prevent multiple renegotiation calls
        /// </summary>
        /// <returns>Current Executing Task</returns>
        protected virtual Task StartOnNegotiationNeededTask()
        {
            const int RENEGOTIATION_CALL_DELAY = 100;

            //We need to reset the timer every time that we call this function
            CancelOnNegotiationNeededTask();

            CancellationToken token;
            lock (_renegotiationLock)
            {
                _cancellationSource = new CancellationTokenSource();
                token = _cancellationSource.Token;
            }
            return Task.Run(async () =>
            {
                try
                {
                    //Call Renegotiation Delayed
                    await Task.Delay(RENEGOTIATION_CALL_DELAY, token);
                }
                catch (TaskCanceledException)
                {
                }

                //Prevent continue with cancellation requested
                if (token.IsCancellationRequested)
                {
                    return;
                }
                else
                {
                    // Only in the stable state (W3C WebRTC section 4.7.3): an offer made in the meantime has
                    // what was added, and the flag is looked at again once the exchange completes.
                    if (_requireRenegotiation && signalingState == RTCSignalingState.stable)
                    {
                        //We Already Subscribe CancelRenegotiationEventTask in Constructor so we dont need to handle with this function again here
                        onnegotiationneeded?.Invoke();
                    }
                }
            }, token);
        }

        /// <summary>
        /// Cancel current Negotiation Event Call to prevent running thread to call OnNegotiationNeeded
        /// </summary>
        protected virtual void CancelOnNegotiationNeededTask()
        {
            lock (_renegotiationLock)
            {
                if (_cancellationSource != null)
                {
                    if (!_cancellationSource.IsCancellationRequested)
                    {
                        _cancellationSource.Cancel();
                    }

                    _cancellationSource.Dispose();
                    _cancellationSource = null;
                }
            }
        }

        /// <summary>
        /// Initialises the SCTP transport. This will result in the DTLS SCTP transport listening
        /// for incoming INIT packets if the remote peer attempts to create the association. The local
        /// peer attempts to establish the association only if the application has created a data
        /// channel and the remote description has a data channel m-line that's taken: without one
        /// the remote peer has no SCTP to answer, and the data channels wait for an exchange that
        /// adds one.
        /// </summary>
        private async Task InitialiseSctpTransport()
        {
            var dtlsTransport = _dtlsHandle?.Transport;
            bool isHeldBack;

            lock (_sctpStartLock)
            {
                // RFC 8841 Sections 10.3 and 10.4: no SCTP association with a remote port of zero, nor
                // without a data channel m-line that's taken.
                isHeldBack = _isRemoteSctpPortZero || _isRemoteDataChannelRejected;
                _isSctpStartHeldBack = isHeldBack;
            }

            if (dtlsTransport == null)
            {
                logger.LogDebug("SCTP transport not started, the DTLS transport has been closed.");
                return;
            }

            if (isHeldBack)
            {
                logger.LogDebug("SCTP transport not started, the remote description has an SCTP port of zero or no data channel that's taken.");

                // Something still has to read the DTLS transport, for the remote party's close_notify if nothing
                // else. It isn't done when SCTP is about to start, as the remote party's INIT could be discarded.
                sctp.StartReceiving(dtlsTransport, _dtlsHandle.IsClient);
                return;
            }

            try
            {
                sctp.OnStateChanged += OnSctpTransportStateChanged;
                sctp.Start(dtlsTransport, _dtlsHandle.IsClient);

                // With no remote description at all (ICE set up without SDP) there's nothing to go by, and
                // the association is attempted as it always was.
                if (DataChannels.Count > 0 &&
                    (RemoteDescription == null || WebRtcSdpProfile.GetDataChannel(RemoteDescription) != null))
                {
                    await InitialiseSctpAssociation().ConfigureAwait(false);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "SCTP exception establishing association, data channels will not be available. {ErrorMessage}", excp.Message);
                sctp.CloseAssociation();
            }
        }

        /// <summary>
        /// Event handler for changes to the SCTP transport state.
        /// </summary>
        /// <param name="state">The new transport state.</param>
        private void OnSctpTransportStateChanged(RTCSctpTransportState state)
        {
            if (state == RTCSctpTransportState.Connected)
            {
                logger.LogDebug("SCTP transport successfully connected.");

                sctp.RTCSctpAssociation.OnDataChannelData += OnSctpAssociationDataChunk;
                sctp.RTCSctpAssociation.OnDataChannelOpened += OnSctpAssociationDataChannelOpened;
                sctp.RTCSctpAssociation.OnNewDataChannel += OnSctpAssociationNewDataChannel;

                // Create new SCTP streams for any outstanding data channel requests.
                foreach (var dataChannel in _dataChannels.ActivatePendingChannels())
                {
                    OpenDataChannel(dataChannel);
                }
            }
            else if (state == RTCSctpTransportState.Closed)
            {
                // W3C WebRTC sections 6.1.2 and 6.2.5: the SCTP transport closes when the association ends, as on
                // a SHUTDOWN or ABORT from the remote party, or when the DTLS transport closes, and each data channel
                // on it is announced as closed. A remote ABORT closes it with an error. Channels already closed, as
                // when the peer connection closes, stay as they are.
                string error = null;

                if (sctp.IsAbortedByRemote)
                {
                    error = "sctp-failure: the remote party aborted the SCTP association" +
                        (string.IsNullOrEmpty(sctp.RemoteAbortReason) ? "." : $", reason: {sctp.RemoteAbortReason}");
                }

                logger.LogDebug("SCTP transport closed{Error}, closing its data channels.", error != null ? $", {error}" : string.Empty);

                foreach (var dataChannel in DataChannels)
                {
                    dataChannel?.AnnounceClosed(error);
                }
            }
        }

        /// <summary>
        /// Event handler for a new data channel being opened by the remote peer.
        /// </summary>
        private void OnSctpAssociationNewDataChannel(ushort streamID, DataChannelTypes type, ushort priority, uint reliability, string label, string protocol)
        {
            logger.LogInformation("WebRTC new data channel opened by remote peer for stream ID {StreamID}, type {Type}, priority {Priority}, reliability {Reliability}, label {Label}, protocol {Protocol}.",
                streamID, type, priority, reliability, label, protocol);

            // TODO: Set priority on the data channel.
            var dc = new RTCDataChannel(sctp, RTCDataChannel.GetInitFromDcepOpen(streamID, type, reliability))
            {
                label = label,
                IsOpened = true,
                readyState = RTCDataChannelState.open,
                protocol = protocol
            };

            if (_dataChannels.AddActiveChannel(dc))
            {
                dc.GotDcepOpen();
                dc.SendDcepAck();
                ondatachannel?.Invoke(dc);
            }
            else
            {
                // RFC 8832 Section 6: an OPEN for a stream that is already in use must not be acknowledged.
                logger.LogWarning("WebRTC duplicate data channel requested for stream ID {StreamID}, ignoring.", streamID);
            }
        }

        /// <summary>
        /// Event handler for the confirmation that a data channel opened by this peer has been acknowledged.
        /// </summary>
        /// <param name="streamID">The ID of the stream corresponding to the acknowledged data channel.</param>
        private void OnSctpAssociationDataChannelOpened(ushort streamID)
        {
            _dataChannels.TryGetChannel(streamID, out var dc);

            string label = dc != null ? dc.label : "<none>";
            logger.LogDebug("WebRTC data channel opened label {Label} and stream ID {StreamID}.", label, streamID);

            if (dc != null)
            {
                dc.GotAck();
            }
            else
            {
                logger.LogWarning("WebRTC data channel got ACK but data channel not found for stream ID {StreamID}.", streamID);
            }
        }

        /// <summary>
        /// Event handler for an SCTP DATA chunk being received on the SCTP association.
        /// </summary>
        private void OnSctpAssociationDataChunk(SctpDataFrame frame)
        {
            if (_dataChannels.TryGetChannel(frame.StreamID, out var dc))
            {
                dc.GotData(frame.StreamID, frame.StreamSeqNum, frame.PPID, frame.UserData);
            }
            else
            {
                logger.LogWarning("WebRTC data channel got data but no channel found for stream ID {StreamID}.", frame.StreamID);
            }
        }

        /// <summary>
        /// When a data channel is requested an SCTP association is needed. This method attempts to 
        /// initialise the association if it is not already available.
        /// </summary>
        private async Task InitialiseSctpAssociation()
        {
            if (sctp.RTCSctpAssociation.State != SctpAssociationState.Established)
            {
                sctp.Associate();
            }

            if (sctp.state != RTCSctpTransportState.Connected)
            {
                TaskCompletionSource<bool> onSctpConnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                sctp.OnStateChanged += (state) =>
                {
                    logger.LogDebug("SCTP transport for create data channel request changed to state {State}.", state);

                    if (state == RTCSctpTransportState.Connected)
                    {
                        onSctpConnectedTcs.TrySetResult(true);
                    }
                    else if (state == RTCSctpTransportState.Closed)
                    {
                        // The association ended before it was set up, as on an ABORT: no point waiting.
                        onSctpConnectedTcs.TrySetResult(false);
                    }
                };

                DateTime startTime = DateTime.Now;

                var completedTask = await Task.WhenAny(onSctpConnectedTcs.Task, Task.Delay(SCTP_ASSOCIATE_TIMEOUT_SECONDS * 1000)).ConfigureAwait(false);

                if (sctp.state != RTCSctpTransportState.Connected)
                {
                    var duration = DateTime.Now.Subtract(startTime).TotalMilliseconds;

                    if (completedTask != onSctpConnectedTcs.Task)
                    {
                        throw new ApplicationException($"SCTP association timed out after {duration:0.##}ms with association in state {sctp.RTCSctpAssociation.State} when attempting to create a data channel.");
                    }
                    else
                    {
                        throw new ApplicationException($"SCTP association failed after {duration:0.##}ms with association in state {sctp.RTCSctpAssociation.State} when attempting to create a data channel.");
                    }
                }
            }
        }

        /// <summary>
        /// The peer connection's transceivers: one for each audio and video stream with a track, in the order of
        /// their m-lines.
        /// </summary>
        /// <remarks>
        /// WebRTC API definition: https://www.w3.org/TR/webrtc/#dom-rtcpeerconnection-gettransceivers. A stream
        /// has one once a track is added for it, or a remote offer has an m-line for it.
        /// </remarks>
        /// <returns>The transceivers. The same stream gives the same object each time.</returns>
        public List<RTCRtpTransceiver> getTransceivers()
        {
            return AudioAndVideoStreams
                .Where(stream => stream.LocalTrack != null || stream.RemoteTrack != null)
                .Select(GetTransceiver)
                .ToList();
        }

        /// <summary>
        /// Adds a new data channel to the peer connection.
        /// </summary>
        /// <remarks>
        /// WebRTC API definition:
        /// https://www.w3.org/TR/webrtc/#methods-11
        ///
        /// With the SCTP association up, the channel is opened, and returned once the remote peer has
        /// acknowledged it. Otherwise it's returned connecting, and opens once the association is up. Until an
        /// offer/answer exchange has had a data channel m-line, the channel raises <see cref="onnegotiationneeded"/>
        /// (W3C WebRTC section 6.1): the next offer adds an m=application line, and once its answer takes it the
        /// SCTP association starts over the DTLS transport the call already has (RFC 8841).
        /// </remarks>
        /// <param name="label">The label used to identify the data channel.</param>
        /// <returns>The data channel created.</returns>
        public async Task<RTCDataChannel> createDataChannel(string label, RTCDataChannelInit init = null)
        {
            logger.LogDebug("Data channel create request for label {Label}.", label);

            if (init?.maxRetransmits != null && init?.maxPacketLifeTime != null)
            {
                // W3C createDataChannel: the two reliability limits are mutually exclusive.
                throw new ArgumentException("A data channel cannot set both maxRetransmits and maxPacketLifeTime.", nameof(init));
            }

            RTCDataChannel channel = new RTCDataChannel(sctp, init)
            {
                label = label,
            };

            if (connectionState == RTCPeerConnectionState.connected && sctp.state == RTCSctpTransportState.Connected)
            {
                _dataChannels.AddActiveChannel(channel);
                OpenDataChannel(channel);

                // Wait for the DCEP ACK from the remote peer.
                TaskCompletionSource<string> isopen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                channel.onopen += () => isopen.TrySetResult(string.Empty);
                channel.onerror += (err) => isopen.TrySetResult(err);
                var error = await isopen.Task.ConfigureAwait(false);

                if (error != string.Empty)
                {
                    throw new ApplicationException($"Data channel creation failed with: {error}");
                }

                return channel;
            }

            if (connectionState == RTCPeerConnectionState.connected && sctp.IsClosed)
            {
                // Closed by a remote SCTP port of zero (RFC 8841 Section 10.4), or after failing to start. The
                // transport's state is closed before it has started as well, so that's no test.
                throw new ApplicationException("The SCTP association has been closed, and a new one isn't supported.");
            }

            // The channel waits for the SCTP association, and opens once it's up.
            _dataChannels.AddPendingChannel(channel);

            if (!IsDataChannelNegotiated())
            {
                // The first data channel needs an offer with an m=application line (W3C WebRTC sections 4.7.3
                // and 6.1). Raised a moment later, in the stable state, like a track's.
                RequireRenegotiation = true;
            }

            // Should the association have come up as the channel was added, it's opened now.
            StartSctpAssociationForPendingChannels();

            return channel;
        }

        /// <summary>
        /// Whether the last completed offer/answer exchange had a data channel m-line, which is what W3C WebRTC
        /// section 4.7.3 looks at for whether data channels need negotiation. One the answer rejected counts as
        /// well: a peer that won't take data channels isn't offered them again with every exchange.
        /// </summary>
        private bool IsDataChannelNegotiated()
            => _currentLocalDescription?.sdp?.Media.Any(x => x.Media == SDPMediaTypesEnum.application) == true;

        /// <summary>
        /// Once an offer/answer exchange completes, or our offer is rolled back, and the signalling state is
        /// stable again: the negotiation-needed flag is updated (W3C WebRTC section 4.7.3), and with a data
        /// channel m-line, the SCTP association starts for the data channels waiting on one.
        /// </summary>
        private void UpdateForCompletedExchange()
        {
            RequireRenegotiation = IsNegotiationNeeded();

            if (DataChannels.Count > 0 && IsDataChannelNegotiated())
            {
                StartSctpAssociationForPendingChannels();
            }
        }

        /// <summary>
        /// Nothing until the exchange completes, when <see cref="UpdateForCompletedExchange"/> works it out.
        /// </summary>
        private protected override bool IsRenegotiationRequiredAfter(SdpType remoteType) => false;

        /// <summary>
        /// Whether the last completed exchange lacks something the application has added or changed (W3C WebRTC
        /// section 4.7.3, "check if negotiation is needed"): a data channel or a stream with no m-line in it, as
        /// when a track is added after the offer was created or the remote peer offered first and couldn't know
        /// of it, or a stream whose direction isn't the one that was offered or answered. An m-line either side
        /// rejected isn't offered again for that.
        /// </summary>
        private bool IsNegotiationNeeded()
        {
            if (DataChannels.Count > 0 && !IsDataChannelNegotiated())
            {
                return true;
            }

            var local = _currentLocalDescription?.sdp;
            var remote = _currentRemoteDescription?.sdp;

            foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text })
            {
                // A stream's m-line is the one of its kind at its index, as the negotiator matches them.
                var localLines = local?.Media.Where(x => x.Media == kind).ToList();
                var remoteLines = remote?.Media.Where(x => x.Media == kind).ToList();
                var streams = MediaStreams.Where(x => x.MediaType == kind).ToList();

                for (int i = 0; i < streams.Count; i++)
                {
                    if (streams[i].LocalTrack == null && streams[i].RemoteTrack == null)
                    {
                        continue;
                    }

                    if (localLines == null || remoteLines == null || i >= localLines.Count || i >= remoteLines.Count)
                    {
                        return true;
                    }

                    if (SdpNegotiator.IsDeclined(localLines[i], local, true) || SdpNegotiator.IsDeclined(remoteLines[i], remote, true))
                    {
                        continue;
                    }

                    var wanted = streams[i].LocalTrack?.OfferStreamStatus ?? streams[i].StatusWithoutLocalTrack;
                    var ours = localLines[i].MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv;
                    var theirs = remoteLines[i].MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv;
                    bool agreed = _currentLocalDescription.type == RTCSdpType.offer
                        ? wanted == ours || wanted == MediaStreamStatusType.Reverse(theirs)
                        : MediaStreamStatusType.GetAnswerMediaStreamStatus(theirs, wanted) == ours;

                    if (!agreed)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Starts the SCTP association for the data channels waiting on one, on a connected call whose SCTP
        /// transport is listening and whose remote description has a data channel m-line that's taken (RFC 8841):
        /// a data channel added to a call that had none. With the association up already, it opens them. Before
        /// DTLS connects there's nothing to do: <see cref="InitialiseSctpTransport"/> starts it then. An exception
        /// starting it, as from a DTLS transport that has failed, goes to the application: it's thrown from
        /// createDataChannel, or from the call that completed the offer/answer exchange.
        /// </summary>
        private void StartSctpAssociationForPendingChannels()
        {
            if (connectionState != RTCPeerConnectionState.connected || !sctp.IsStarted || sctp.IsClosed ||
                !_dataChannels.HasPendingChannels)
            {
                return;
            }

            if (sctp.state == RTCSctpTransportState.Connected)
            {
                foreach (var dataChannel in _dataChannels.ActivatePendingChannels())
                {
                    OpenDataChannel(dataChannel);
                }
                return;
            }

            lock (_sctpStartLock)
            {
                if (_isRemoteSctpPortZero || _isRemoteDataChannelRejected)
                {
                    return;
                }
            }

            if (WebRtcSdpProfile.GetDataChannel(RemoteDescription) != null &&
                sctp.RTCSctpAssociation.State == SctpAssociationState.Closed)
            {
                // The remote peer is likely to start the association too, once it has the answer: the two INITs
                // make one association (RFC 9260 Section 5.2.1). The channels open once it's up
                // (OnSctpTransportStateChanged).
                logger.LogDebug("The offer/answer exchange has a data channel m-line, starting the SCTP association for the data channels waiting on one.");
                sctp.Associate();
            }
        }

        /// <summary>
        /// Sends the Data Channel Establishment Protocol (DCEP) OPEN message to configure the data
        /// channel on the remote peer.
        /// </summary>
        /// <param name="dataChannel">The data channel to open.</param>
        private void OpenDataChannel(RTCDataChannel dataChannel)
        {
            if (dataChannel.negotiated)
            {
                logger.LogDebug("WebRTC data channel negotiated out of band with label {Label} and stream ID {StreamID}; invoking open event", dataChannel.label, dataChannel.id);
                dataChannel.GotAck();
            }
            else if (dataChannel.id.HasValue)
            {
                logger.LogDebug("WebRTC attempting to open data channel with label {Label} and stream ID {StreamID}.", dataChannel.label, dataChannel.id);
                dataChannel.SendDcepOpen();
            }
            else
            {
                logger.LogError("Attempt to open a data channel without an assigned ID has failed.");
            }
        }

        /// <summary>
        ///  DtlsHandshake requires DtlsSrtpTransport to work.
        ///  DtlsSrtpTransport is similar to C++ DTLS class combined with Srtp class and can perform 
        ///  Handshake as Server or Client in same call. The constructor of transport require a DtlsStrpClient 
        ///  or DtlsSrtpServer to work.
        /// </summary>
        /// <param name="dtlsHandle">The DTLS transport handle to perform the handshake with.</param>
        /// <returns>True if the DTLS handshake is successful or false if not.</returns>
        private bool DoDtlsHandshake(DtlsSrtpTransport dtlsHandle)
        {
            logger.LogDebug("RTCPeerConnection DoDtlsHandshake started.");

            var rtpChannel = PrimaryStream.GetRTPChannel();

            dtlsHandle.OnDataReady += (buf) =>
            {
                //logger.LogDebug($"DTLS transport sending {buf.Length} bytes to {AudioDestinationEndPoint}.");
                rtpChannel.Send(RTPChannelSocketsEnum.RTP, PrimaryStream.DestinationEndPoint, buf);
            };

            var handshakeResult = dtlsHandle.DoHandshake(out var handshakeError);

            if (!handshakeResult)
            {
                handshakeError = handshakeError ?? "unknown";
                logger.LogWarning("RTCPeerConnection DTLS handshake failed with error {HandshakeError}.", handshakeError);
                SetDtlsState(dtlsHandle, RTCDtlsTransportState.failed, handshakeError);
                Close("dtls handshake failed");
                return false;
            }
            else
            {
                logger.LogDebug("RTCPeerConnection DTLS handshake result {HandshakeResult}, is handshake complete {IsHandshakeComplete}.",
                    handshakeResult, dtlsHandle.IsHandshakeComplete());

                var expectedFp = RemotePeerDtlsFingerprint;
                var remoteFingerprint = DtlsUtils.Fingerprint(expectedFp.algorithm, dtlsHandle.GetRemoteCertificate().GetCertificateAt(0));

                if (!string.Equals(remoteFingerprint.value, expectedFp.value, StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogWarning("RTCPeerConnection remote certificate fingerprint mismatch, expected {ExpectedFingerprint}, actual {RemoteFingerprint}.", expectedFp, remoteFingerprint);
                    SetDtlsState(dtlsHandle, RTCDtlsTransportState.failed, "fingerprint mismatch", remoteFingerprint.ToString());
                    Close("dtls fingerprint mismatch");
                    return false;
                }
                else
                {
                    logger.LogDebug("RTCPeerConnection remote certificate fingerprint matched expected value of {RemoteFingerprintValue} for {RemoteFingerprintAlgorithm}.", remoteFingerprint.value, remoteFingerprint.algorithm);

                    SetGlobalSecurityContext(dtlsHandle.ProtectRTP,
                        dtlsHandle.UnprotectRTP,
                        dtlsHandle.ProtectRTCP,
                        dtlsHandle.UnprotectRTCP);


                    IsDtlsNegotiationComplete = true;
                    SetDtlsState(dtlsHandle, RTCDtlsTransportState.connected, null, remoteFingerprint.ToString());

                    return true;
                }
            }
        }

        /// <summary>
        /// Event handler for TLS alerts from the DTLS transport.
        /// </summary>
        /// <param name="alertLevel">The level of the alert: warning or critical.</param>
        /// <param name="alertType">The type of the alert.</param>
        /// <param name="alertDescription">An optional description for the alert.</param>
        private void OnDtlsAlert(TlsAlertLevelsEnum alertLevel, TlsAlertTypesEnum alertType, string alertDescription)
        {
            if (alertType == TlsAlertTypesEnum.CloseNotify)
            {
                logger.LogDebug("Closing peer connection as a result of DTLS close notification.");

                // A DTLS close_notify from the remote peer means the secure
                // channel is gone -- the entire peer connection is no longer
                // usable. Per the WebRTC spec the RTCDtlsTransport state moves
                // to "closed" which propagates to the RTCPeerConnection.
                // libwebrtc, Firefox and pion all close the whole peer
                // connection at this point.
                //
                // Without this Close() call the SCTP association alone is
                // closed but the underlying RTP/UDP socket keeps running and
                // continues to send periodic STUN consent freshness checks +
                // RTP/RTCP packets at the now-gone remote port. The remote
                // OS responds with ICMP "port unreachable" for each one,
                // which surfaces as a tight loop of
                //   SocketException UdpReceiver.EndReceiveFrom (ConnectionReset)
                // warnings until the application shuts itself down.
                Close("Remote DTLS close notification received");
            }
            else
            {
                string alertMsg = !string.IsNullOrEmpty(alertDescription) ? $": {alertDescription}" : ".";
                logger.LogWarning("DTLS unexpected {AlertLevel} alert {AlertType}{AlertMsg}", alertLevel, alertType, alertMsg);
            }
        }

        /// <summary>
        /// Event handler for the DTLS transport failing after the handshake, on a fatal alert from the remote party
        /// or an error at this end.
        /// </summary>
        /// <remarks>
        /// RFC 6347 has a fatal alert end the DTLS connection, and it can't be used again. As for a failed handshake
        /// the DTLS transport moves to failed (W3C WebRTC section 5.5) and the peer connection is closed.
        /// </remarks>
        /// <param name="excp">The exception the DTLS transport failed with.</param>
        private void OnDtlsReceiveFailed(Exception excp)
        {
            if (!IsClosed)
            {
                logger.LogWarning("Closing peer connection as its DTLS transport failed. {ErrorMessage}", excp.Message);
                SetDtlsState(_dtlsHandle, RTCDtlsTransportState.failed, excp.Message, DtlsTransportInfo?.RemoteFingerprint);
                Close("DTLS transport failed");
            }
        }

        /// <summary>
        /// Close the session if the instance is out of scope.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            Close("disposed");
        }

        /// <summary>
        /// Close the session if the instance is out of scope.
        /// </summary>
        public override void Dispose()
        {
            Close("disposed");
        }
    }
}
