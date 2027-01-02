//-----------------------------------------------------------------------------
// Filename: MediaStream.cs
//
// Description: Define a Media Stream to centralize all related objects: local/remote tracks, rtcp session, ip end point
// The goal is to simplify RTPSession class
//
// Author(s):
// Christophe Irles
//
// History:
// 05 Apr 2022	Christophe Irles        Created (based on existing code from previous RTPSession class)
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    public partial class MediaStream
    {
        protected internal class PendingPackages
        {
            public RTPHeader hdr;
            public int localPort;
            public IPEndPoint remoteEndPoint;
            public byte[] buffer;

            public PendingPackages() { }

            public PendingPackages(RTPHeader hdr, int localPort, IPEndPoint remoteEndPoint, byte[] buffer)
            {
                this.hdr = hdr;
                this.localPort = localPort;
                this.remoteEndPoint = remoteEndPoint;
                this.buffer = buffer;
            }
        }

        protected object _pendingPackagesLock = new object();
        protected List<PendingPackages> _pendingPackagesBuffer = new List<PendingPackages>();

        private static  readonly ILogger logger = LogFactory.CreateLogger<MediaStream>();

        private RtpSessionConfig RtpSessionConfig;

        protected SecureContext SecureContext;
        protected SrtpHandler SrtpHandler;

        /// <summary>
        /// Best-effort SDES only: the offer and answer settled on plain RTP for this stream (the far
        /// end didn't take up our crypto, or offered none). Until then the stream is treated as
        /// secure, holding back media until its keys are known.
        /// </summary>
        internal bool IsPlainRtpAgreed { get; private set; }

        /// <summary>
        /// Best-effort SDES only: the far end uses the RTP/SAVP profile for this stream (it offered
        /// or answered it), so our offers keep to it rather than RTP/AVP.
        /// </summary>
        internal bool UsesSecureProfile { get; set; }

        private RTPReorderBuffer RTPReorderBuffer = null;
        private readonly object _fecReceiveLock = new object();
        private RtpFecReceiveBuffer _fecReceiveBuffer;
        private TimeSpan? _explicitReceiveWait;
        private uint? _fecReceiveSsrc;
        private IPEndPoint _fecRemoteEndPoint;
        private Func<long> _fecReceiveClock;
        private Func<Action, IRtpFecReceiveTimer> _fecReceiveTimerFactory;

        MediaStreamTrack m_localTrack;
        MediaStreamTrack m_remoteTrack;

        protected RTPChannel rtpChannel = null;

        protected bool _isClosed = false;

        /// <summary>
        /// How long after the stream closes that sends are dropped quietly. A media source runs on
        /// its own thread and cannot be stopped synchronously with the close, so a short tail of
        /// sends is expected even from correct application code and is not worth reporting.
        /// </summary>
        public const int CLOSED_SEND_GRACE_PERIOD_MS = 2000;

        /// <summary>
        /// The minimum interval between warnings once sends are still arriving after the grace
        /// period. By then the media source genuinely has not been stopped, which the application
        /// needs to be told, but not once per packet.
        /// </summary>
        public const int CLOSED_SEND_WARNING_INTERVAL_MS = 5000;

        /// <summary>
        /// How many dropped sends between consulting the clock. The drop path runs at the media
        /// frame rate so it must not take a timestamp for every packet.
        /// </summary>
        private const int CLOSED_SEND_CLOCK_CHECK_INTERVAL = 50;

        private long _closedAtTicks = 0;                 // When the stream closed, 0 while it is open.
        private long _sendsAfterClose = 0;               // Sends dropped since the stream closed.
        private long _lastClosedSendWarningTicks = 0;    // When the last of those was reported, 0 if none has been.
        private int _reportedUnsendableStatus = -1;      // The recvonly or inactive status a dropped send was last reported for, -1 if none.
        private int _reportedUnknownPayloadType = -1;    // The last payload type without a format a packet was reported for, -1 if none.
        /// <summary>
        /// The packets sent, kept while generic NACK (RFC 4585) is negotiated so lost ones can be sent again.
        /// </summary>
        private RtpPacketResendBuffer _resendBuffer;

        /// <summary>
        /// Added to the round trip time to get how long a resent packet may still be on its way, during which
        /// further requests for the same packet are ignored.
        /// </summary>
        private static readonly TimeSpan ResendInFlightMargin = TimeSpan.FromMilliseconds(5);

        /// <summary>
        /// Times the packets kept for resending. Unlike the system clock it never jumps.
        /// </summary>
        private static readonly Stopwatch ResendClock = Stopwatch.StartNew();

        /// <summary>
        /// Moves the timestamp of frames sent with the duration based send methods on across pauses in sending.
        /// </summary>
        private readonly RtpSendTimeline _sendTimeline = new RtpSendTimeline();

        /// <summary>
        /// The capture time, from <see cref="Stopwatch.GetTimestamp"/>, of the frame a send method with a capture time
        /// is sending, for <see cref="PrepareSendTimestamp"/>. Set for the length of the send, in a try whose finally
        /// sets it back to null, so a send that stops early doesn't leave it for the next frame.
        /// </summary>
        private protected long? _sendingCaptureTimestamp;

        /// <summary>
        /// When the media of the frame being sent was sampled, for the sender reports and abs-capture-time.
        /// </summary>
        private readonly RtpSentFrameTimes _sentFrameTimes = new RtpSentFrameTimes();

        public int Index = -1;

        /// <summary>
        /// Tracks the global order in which this stream was added to the session,
        /// across all media types. Used to preserve m-line ordering per RFC 3264 §8.
        /// </summary>
        public int MediaInsertionOrder = -1;

        /// <summary>
        /// Our answer to the remote offer rejects this stream's m-line with port 0: the offer declined it (port
        /// 0), or it can't be taken (no format in common, or crypto that can't be agreed). Set by each remote
        /// description.
        /// </summary>
        internal bool RejectedInAnswer { get; set; }

        /// <summary>
        /// The direction the stream's m-line keeps once the application removes its local track: the next offer
        /// gives the stream a local track with it. Inactive for SIP, which declines the stream with port 0 (RFC
        /// 3264 section 8.2); for WebRTC the direction it had without sending (RFC 9429 section 4.1.3, W3C
        /// WebRTC removeTrack), so a sendrecv stream still receives.
        /// </summary>
        internal MediaStreamStatusEnum StatusWithoutLocalTrack { get; set; } = MediaStreamStatusEnum.Inactive;

        /// <summary>
        /// Snapshot of the negotiated track's forward error correction policy.
        /// </summary>
        internal RtpUlpfecConfig FecConfig { get; private set; } = new RtpUlpfecConfig();

        /// <summary>
        /// The active RFC 5109 / RFC 2198 FEC encoder when FEC is negotiated and enabled.
        /// </summary>
        public RtpUlpfecEncoder FecEncoder { get; private set; }

        /// <summary>
        /// The active RFC 5109 / RFC 2198 FEC decoder when FEC is negotiated and enabled.
        /// </summary>
        public RtpUlpfecDecoder FecDecoder { get; private set; }

        /// <summary>
        /// Metrics tracking media sends, FEC repair generation, send rates, and impairment drops.
        /// </summary>
        public RtpFecMetrics FecMetrics { get; } = new RtpFecMetrics();

        /// <summary>
        /// Counters for the generic NACKs (RFC 4585) received for this stream and the packets sent again because of them.
        /// </summary>
        public RtpRetransmissionMetrics RetransmissionMetrics { get; } = new RtpRetransmissionMetrics();

        /// <summary>
        /// Enables ULPFEC / RED forward error correction on this stream with the negotiated payload types.
        /// </summary>
        internal void EnableUlpfec(int redPayloadType, int ulpfecPayloadType, int mediaPayloadType, RtpUlpfecConfig config = null)
        {
            var fecConfig = config?.Clone() ?? new RtpUlpfecConfig();
            if (fecConfig.MaxReceiveRepairWait < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(config), "The receive repair wait cannot be negative.");
            }
            lock (_fecReceiveLock)
            {
                FecConfig = fecConfig;
                _fecReceiveBuffer?.Dispose();
                _fecReceiveSsrc = null;
                ResetFecFraming();
                FecEncoder = new RtpUlpfecEncoder(redPayloadType, ulpfecPayloadType, mediaPayloadType, FecConfig);
                FecDecoder = new RtpUlpfecDecoder(redPayloadType, ulpfecPayloadType);
                _fecReceiveBuffer = CreateFecReceiveBuffer();
                logger.LogInformation("ULPFEC enabled on {MediaType} stream. RED PT={RedPt}, ULPFEC PT={FecPt}, Media PT={MediaPt}, Overhead={Overhead:P1}.",
                    MediaType, redPayloadType, ulpfecPayloadType, mediaPayloadType, FecConfig.TargetOverheadFraction);
            }
        }

        /// <summary>
        /// Disables forward error correction on this stream.
        /// </summary>
        internal void DisableUlpfec(string reason = null)
        {
            lock (_fecReceiveLock)
            {
                if (FecEncoder == null && FecDecoder == null && _fecReceiveBuffer != null && WantsReceiveBuffer)
                {
                    // FEC was already off, and the buffer holding frames for generic NACK is left alone.
                    return;
                }

                _fecReceiveBuffer?.Dispose();
                _fecReceiveBuffer = null;
                _fecReceiveSsrc = null;
                ResetFecFraming();
                if (FecEncoder != null || FecDecoder != null)
                {
                    logger.LogInformation("ULPFEC disabled on {MediaType} stream. Reason: {Reason}", MediaType, reason ?? "Disabled by caller");
                    FecEncoder = null;
                    FecDecoder = null;
                }
                if (WantsReceiveBuffer)
                {
                    _fecReceiveBuffer = CreateFecReceiveBuffer();
                }
            }
        }

        /// <summary>
        /// Whether received video goes through the receive buffer, to be held until what's missing is repaired: by
        /// ULPFEC, or by the sender sending it again after a generic NACK.
        /// </summary>
        private bool WantsReceiveBuffer => MediaType == SDPMediaTypesEnum.video && !IsClosed && (FecDecoder != null || _nackAgreed);

        /// <summary>
        /// Creates or removes the receive buffer to match what's agreed, and keeps its wait up to date.
        /// </summary>
        private void UpdateReceiveBuffer()
        {
            RtpFecReceiveBuffer keep = null;
            lock (_fecReceiveLock)
            {
                if (WantsReceiveBuffer)
                {
                    if (_fecReceiveBuffer == null)
                    {
                        _fecReceiveSsrc = null;
                        ResetFecFraming();
                        _fecReceiveBuffer = CreateFecReceiveBuffer();
                    }
                    else
                    {
                        keep = _fecReceiveBuffer;
                    }
                }
                else if (_fecReceiveBuffer != null)
                {
                    _fecReceiveBuffer.Dispose();
                    _fecReceiveBuffer = null;
                    _fecReceiveSsrc = null;
                    ResetFecFraming();
                }
            }

            if (keep != null)
            {
                // Outside the lock: a shorter wait can deliver frames, and so call the application.
                _appliedReceiveWait = ReceiveRepairWait;
                keep.SetRepairWait(_appliedReceiveWait);
            }
        }

        private RtpFecReceiveBuffer CreateFecReceiveBuffer()
        {
            RtpFecReceiveBuffer receiver = null;
            _appliedReceiveWait = ReceiveRepairWait;
            receiver = new RtpFecReceiveBuffer(_appliedReceiveWait,
                (packet, framingSequence) =>
                {
                    Action deliver = null;
                    SDPAudioVideoMediaFormat? format = null;
                    lock (_fecReceiveLock)
                    {
                        if (!IsClosed && ReferenceEquals(_fecReceiveBuffer, receiver))
                        {
                            format = LocalTrack?.GetFormatForPayloadID(packet.Header.PayloadType);
                            if (format.HasValue && format.Value.IsVideoMediaCodec)
                            {
                                if (RemoteTrack != null) RemoteTrack.LastRemoteSeqNum = packet.Header.SequenceNumber;
                                deliver = PrepareFecRtpPacket(_fecRemoteEndPoint, packet, format.Value, framingSequence);
                            }
                        }
                    }
                    // Preparing framing state is fenced against reset; application callbacks
                    // run outside the receive lock and cannot populate a replacement framer.
                    if (deliver != null && !IsClosed && ReferenceEquals(_fecReceiveBuffer, receiver))
                    {
                        deliver();
                        NoteDeliveredMedia(packet, format.Value);
                    }
                }, _fecReceiveClock, _fecReceiveTimerFactory, IsFecFrameStart, OnReceivedMediaLost);
            return receiver;
        }

        internal void SetFecReceiveTiming(Func<long> clock, Func<Action, IRtpFecReceiveTimer> timerFactory)
        {
            _fecReceiveClock = clock;
            _fecReceiveTimerFactory = timerFactory;
        }

        internal void ResetFecReceiveState()
        {
            lock (_fecReceiveLock)
            {
                if (FecDecoder == null && _fecReceiveBuffer == null) return;
                FecDecoder?.Reset();
                // Replace the coordinator so an arrival already decoded before this reset cannot
                // re-enter the new source's window after releasing _fecReceiveLock.
                _fecReceiveBuffer?.Dispose();
                _fecReceiveBuffer = WantsReceiveBuffer ? CreateFecReceiveBuffer() : null;
                _fecReceiveSsrc = null;
                ResetFecFraming();
            }
        }

        protected virtual void ResetFecFraming() { }

        protected virtual Action PrepareFecRtpPacket(IPEndPoint remoteEndPoint, RTPPacket packet,
            SDPAudioVideoMediaFormat format, ushort framingSequence)
            => () => ProcessRtpPacket(remoteEndPoint, packet, format);

        /// <summary>
        /// Whether <see cref="IsFecFrameStart"/> can tell where the codec's frames start.
        /// </summary>
        private static bool HasFrameStartDetection(SDPAudioVideoMediaFormat format)
        {
            string codec = format.Name();
            return format.IsH264 || format.isH265 ||
                codec.Equals("VP8", StringComparison.OrdinalIgnoreCase) ||
                codec.Equals("VP9", StringComparison.OrdinalIgnoreCase) ||
                codec.Equals("AV1", StringComparison.OrdinalIgnoreCase) ||
                codec.Equals("JPEG", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsFecFrameStart(RTPPacket packet)
        {
            var format = LocalTrack?.GetFormatForPayloadID(packet.Header.PayloadType);
            var payload = packet.GetPayloadBytes();
            if (!format.HasValue || payload.Length == 0) return false;
            string codec = format.Value.Name();
            if (codec.Equals("VP8", StringComparison.OrdinalIgnoreCase))
            {
                return (payload[0] & 0x1f) == 0x10;
            }
            if (format.Value.IsH264)
            {
                int nalType = payload[0] & 0x1f;
                return (nalType >= 1 && nalType <= 24) ||
                    ((nalType == 28 || nalType == 29) && payload.Length > 1 && (payload[1] & 0x80) != 0);
            }
            if (codec.Equals("VP9", StringComparison.OrdinalIgnoreCase)) return (payload[0] & 0x08) != 0;
            if (codec.Equals("AV1", StringComparison.OrdinalIgnoreCase)) return (payload[0] & 0x80) == 0;
            if (format.Value.isH265 && payload.Length >= 2)
            {
                int nalType = (payload[0] >> 1) & 0x3f;
                return nalType < 49 || (nalType == 49 && payload.Length > 2 && (payload[2] & 0x80) != 0);
            }
            if (codec.Equals("JPEG", StringComparison.OrdinalIgnoreCase) && payload.Length >= 8)
            {
                return payload[1] == 0 && payload[2] == 0 && payload[3] == 0;
            }
            return false;
        }

        /// <summary>
        /// Fires when the connection for a media type is classified as timed out due to not
        /// receiving any RTP or RTCP packets within the given period.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum> OnTimeoutByIndex;

        /// <summary>
        /// Gets fired when an RTCP report is sent. This event is for diagnostics only.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum, RTCPCompoundPacket> OnSendReportByIndex;

        /// <summary>
        /// Gets fired for each generic NACK (RFC 4585) received for this stream, once the packets it reported lost
        /// have been sent again. Parameters are:
        ///  - every sequence number the NACK reported lost, in the order reported,
        ///  - those that could not be sent again because they were no longer kept, which usually calls for a key frame.
        /// </summary>
        public event Action<IReadOnlyList<ushort>, IReadOnlyList<ushort>> OnNackReceived;

        /// <summary>
        /// Gets fired when an RTP packet is received from a remote party.
        /// Parameters are:
        ///  - index of the AudioStream or VideoStream
        ///  - Remote endpoint packet was received from,
        ///  - The media type the packet contains, will be audio or video,
        ///  - The full RTP packet.
        /// </summary>
        public event Action<int, IPEndPoint, SDPMediaTypesEnum, RTPPacket> OnRtpPacketReceivedByIndex;

        /// <summary>
        /// Fires when RTP from the remote party starts arriving from an address other than the one
        /// expected (their SDP's, or ICE's), and the stream switches to sending there: a NAT between
        /// the parties, most likely. The parameters are the stream's index, its media type, the address
        /// it was sending to, and the one it now sends to. Only fires for a switch the stream accepts
        /// (see <see cref="AcceptRtpFromAny"/>); RTP from an address that's turned away is only logged.
        /// Nor does it fire for RTP from another address ICE has authenticated as the remote party's,
        /// which is accepted without a switch: where to send stays ICE's choice.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum, IPEndPoint, IPEndPoint> OnRtpEndPointSwitchedByIndex;

        /// <summary>
        /// The SRTP packets on this stream that couldn't be unprotected, by why (the keys differ, or a
        /// replay). Zero for a stream without SRTP.
        /// </summary>
        public SrtpErrorCounts SrtpErrors { get; } = new SrtpErrorCounts();

        /// <summary>
        /// The SRTCP packets for this stream that couldn't be unprotected, by why.
        /// </summary>
        public SrtpErrorCounts SrtcpErrors { get; } = new SrtpErrorCounts();

        /// <summary>
        /// Gets fired when an RTP Header packet is received from a remote party.
        /// Parameters are:
        ///  - index of the AudioStream or VideoStream
        ///  - Remote endpoint packet was received from,
        ///  - The media type the packet contains, will be audio or video,
        ///  - The RTP Header exension URI.
        /// </summary>
        public event Action<int, IPEndPoint, SDPMediaTypesEnum, string, object> OnRtpHeaderReceivedByIndex;

        /// <summary>
        /// Gets fired when an RTP event is detected on the remote call party's RTP stream.
        /// </summary>
        public event Action<int, IPEndPoint, RTPEvent, RTPHeader> OnRtpEventByIndex;

        /// <summary>
        /// Gets fired when an RTCP report is received. This event is for diagnostics only.
        /// </summary>
        public event Action<int, IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> OnReceiveReportByIndex;

        public event Action<bool> OnIsClosedStateChanged;

        public bool AcceptRtpFromAny { get; set; } = false;

        /// <summary>
        /// Indicates whether the session has been closed. Once a session is closed it cannot
        /// be restarted.
        /// </summary>
        public bool IsClosed
        {
            get
            {
                return _isClosed;
            }
            set
            {
                if (_isClosed == value)
                {
                    return;
                }
                _isClosed = value;

                // Stamp the transition so sends arriving afterwards can distinguish the expected
                // shutdown tail from a media source that was never stopped.
                Interlocked.Exchange(ref _closedAtTicks, _isClosed ? DateTime.Now.Ticks : 0);
                Interlocked.Exchange(ref _sendsAfterClose, 0);
                Interlocked.Exchange(ref _lastClosedSendWarningTicks, 0);

                //Clear previous buffer
                ClearPendingPackages();

                FecEncoder?.Reset();
                ResetFecReceiveState();

                if (_isClosed)
                {
                    StopLossFeedback();
                    StopTransportFeedback();
                }

                OnIsClosedStateChanged?.Invoke(_isClosed);
            }
        }

        /// <summary>
        /// In order to detect RTP events from the remote party this property needs to
        /// be negotiated to a common payload ID. RTP events are typically DTMF tones.
        /// Once a remote description is set it's the payload ID of the audio stream's
        /// telephone-event format, or zero if it has none.
        /// </summary>
        public int NegotiatedRtpEventPayloadID { get; set; } = RTPSession.DEFAULT_DTMF_EVENT_PAYLOAD_ID;

        /// <summary>
        /// The telephone-event payload ID we put in our SDP offer, when the remote party's answer
        /// used a different one. Per RFC 3264 the answerer sends its RTP events on the payload ID
        /// we offered, so incoming packets with this ID are treated as RTP events as well as those
        /// with <see cref="NegotiatedRtpEventPayloadID"/>. Zero when not needed.
        /// </summary>
        public int OfferedRtpEventPayloadID { get; internal set; }

        /// <summary>
        /// To type of this media
        /// </summary>
        public SDPMediaTypesEnum MediaType { get; set; }

        /// <summary>
        /// The local track. Will be null if we are not sending this media.
        /// </summary>
        public MediaStreamTrack LocalTrack
        {
            get
            {
                return m_localTrack;
            }
            set
            {
                m_localTrack = value;
                _resendBuffer?.Clear();
                if (m_localTrack != null)
                {
                    // Need to create a sending SSRC and set it on the RTCP session. 
                    if (RtcpSession != null)
                    {
                        RtcpSession.Ssrc = m_localTrack.Ssrc;
                    }

                    if (MediaType == SDPMediaTypesEnum.audio)
                    {
                        AddDefaultRTPEventFormat(m_localTrack);
                    }
                }
            }
        }

        /// <summary>
        /// Adds telephone-event to a local audio track's formats, unless the track has no DTMF support or
        /// already has the payload type, as a stream does with the local track it's given.
        /// </summary>
        internal static void AddDefaultRTPEventFormat(MediaStreamTrack audioTrack)
        {
            if (audioTrack.Capabilities != null && !audioTrack.NoDtmfSupport &&
                !audioTrack.Capabilities.Any(x => x.ID == RTPSession.DEFAULT_DTMF_EVENT_PAYLOAD_ID))
            {
                audioTrack.Capabilities.Add(DefaultRTPEventFormat);
            }
        }

        /// <summary>
        /// The remote track. Will be null if the remote party is not sending this media
        /// </summary>
        public MediaStreamTrack RemoteTrack
        {
            get
            {
                return m_remoteTrack;
            }
            set
            {
                if (!ReferenceEquals(m_remoteTrack, value))
                {
                    ResetFecReceiveState();
                }
                m_remoteTrack = value;
            }
        }

        /// <summary>
        /// The identification-tag (a=mid) of this stream's m= section in the remote description,
        /// or null if it had none.
        /// </summary>
        internal string MediaID { get; set; }

        /// <summary>
        /// The codec preferences of the stream's transceiver (<see cref="RTCRtpTransceiver.setCodecPreferences"/>):
        /// entries of the local track's supported formats, most preferred first, or null for none. Replaced, never
        /// changed in place.
        /// </summary>
        internal List<SDPAudioVideoMediaFormat> CodecPreferences { get; set; }

        /// <summary>
        /// The formats our last offer set as the local description had for the stream, where codec preferences
        /// chose them, for the remote answer to it to be negotiated against; null where the offer had the local
        /// track's formats.
        /// </summary>
        internal List<SDPAudioVideoMediaFormat> OfferedFormats { get; set; }

        /// <summary>
        /// What the last remote offer agreed for the stream before its codec preferences, for an answer created
        /// after the application changes them. Null once an exchange of ours or a remote answer has followed.
        /// </summary>
        internal SdpOfferAgreement OfferAgreement { get; set; }

        /// <summary>
        /// The ID of the MID header extension in the remote description's m= section for this
        /// stream, or 0 if it wasn't there.
        /// </summary>
        internal int RemoteMidHeaderExtensionId
        {
            get
            {
                var extensions = RemoteTrack?.HeaderExtensions;
                if (extensions != null)
                {
                    foreach (var ext in extensions.Values)
                    {
                        if (ext is SdesMidExtension)
                        {
                            return ext.Id;
                        }
                    }
                }

                return 0;
            }
        }

        /// <summary>
        /// The MID header extension sent on this stream's RTP packets, or null if none is sent.
        /// </summary>
        private volatile SdesMidExtension _sendMidExtension;

        /// <summary>
        /// Stands in for a track without header extensions when sending, so the dictionary's struct enumerator is kept.
        /// </summary>
        private static readonly Dictionary<int, RTPHeaderExtension> NoHeaderExtensions = new Dictionary<int, RTPHeaderExtension>();

        /// <summary>
        /// Set once an RTCP reception report from the remote party has covered the local SSRC
        /// in <see cref="_midAcknowledgedSsrc"/>.
        /// </summary>
        private volatile bool _isMidAcknowledged;

        private uint _midAcknowledgedSsrc;

        /// <summary>
        /// The reporting session for this media stream.
        /// </summary>
        public RTCPSession RtcpSession { get; set; }

        /// <summary>
        /// The remote RTP end point this stream is sending media to.
        /// </summary>
        public IPEndPoint DestinationEndPoint
        {
            get => m_destinationEndPoint;
            set
            {
                if (!Equals(m_destinationEndPoint, value))
                {
                    _resendBuffer?.Clear();
                }

                m_destinationEndPoint = value;
            }
        }

        private IPEndPoint m_destinationEndPoint;

        /// <summary>
        /// The remote RTP control end point this stream is sending to RTCP reports for the media stream to.
        /// </summary>
        public IPEndPoint ControlDestinationEndPoint { get; set; }

        /// <summary>
        /// This endpoint is used when a relay server (TURN) is being used for the RTP session. All RTP and RTCP
        /// packets will be sent through the relay instead of directly to the DestinationEndPoint and the
        /// ControlDestinationEndPoint.
        /// </summary>
        public TurnRelayEndPoint RtpRelayEndPoint { get; set; }

        /// <summary>
        /// Not used: RTCP goes through the same relay as RTP, <see cref="RtpRelayEndPoint"/>.
        /// </summary>
        public IPEndPoint RelayControlDestinationEndPoint { get; set; }

        /// <summary>
        /// If set to true indicates the RTP and RTCP sockets are for a relay server (TURN).
        /// All traffic for the session should then be sent to/from the relay and not updated.
        /// </summary>
        public bool IsUsingRelayEndPoint => RtpRelayEndPoint != null;

        /// <summary>
        /// Whether a SIP offer of ours asks for rtcp-mux for the stream (RFC 5761 section 5.1.1): the session has no RTCP
        /// socket, the stream is relayed, or it's already agreed, so a re-offer (hold, say) keeps it. The SDP gives only
        /// the relay's RTP port, so RTCP the remote party sent to the port after it would be lost. An answer of ours
        /// agrees whenever it's offered.
        /// </summary>
        internal bool OffersRtcpMux => IsRtcpMultiplexed || IsUsingRelayEndPoint;

        /// <summary>
        /// Whether our last offer set as the local description had a=rtcp-mux for the stream. An answer can't agree
        /// to it otherwise (RFC 5761 section 5.1.1).
        /// </summary>
        internal bool OfferedRtcpMux { get; set; }

        /// <summary>
        /// Whether the last exchange agreed rtcp-mux for the stream: the remote offer had it, which our answer always
        /// takes, or our offer and the remote answer did.
        /// </summary>
        internal bool IsRtcpMuxAgreed { get; set; }

        /// <summary>
        /// Whether the stream's RTCP goes to and from the same ports as its RTP: agreed in the SDP, or the session
        /// has no RTCP socket.
        /// </summary>
        internal bool IsRtcpMultiplexed => RtpSessionConfig.IsRtcpMultiplexed || IsRtcpMuxAgreed;

        /// <summary>
        /// Where RTCP goes for a remote RTP end point: the same one if it's multiplexed, otherwise the next port (RFC
        /// 3550 section 11).
        /// </summary>
        private IPEndPoint GetControlEndPoint(IPEndPoint rtpEndPoint) =>
            IsRtcpMultiplexed ? rtpEndPoint : new IPEndPoint(rtpEndPoint.Address, rtpEndPoint.Port + 1);

        /// <summary>
        /// Default RTP event format that we support.
        /// </summary>
        public static SDPAudioVideoMediaFormat DefaultRTPEventFormat
        {
            get
            {
                return new SDPAudioVideoMediaFormat(
                                SDPMediaTypesEnum.audio,
                                RTPSession.DEFAULT_DTMF_EVENT_PAYLOAD_ID,
                                SDP.TELEPHONE_EVENT_ATTRIBUTE,
                                RTPSession.DEFAULT_AUDIO_CLOCK_RATE,
                                SDPAudioVideoMediaFormat.DEFAULT_AUDIO_CHANNEL_COUNT,
                                "0-16");
            }
        }

        public MediaStream(RtpSessionConfig config, int index)
        {
            RtpSessionConfig = config;
            this.Index = index;
        }

        public void AddBuffer(TimeSpan dropPacketTimeout)
        {
            if (dropPacketTimeout < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(dropPacketTimeout));
            RTPReorderBuffer = new RTPReorderBuffer(dropPacketTimeout);
            _explicitReceiveWait = dropPacketTimeout;
            _appliedReceiveWait = dropPacketTimeout;
            _fecReceiveBuffer?.SetRepairWait(dropPacketTimeout);
        }

        public void RemoveBuffer(TimeSpan dropPacketTimeout)
        {
            RTPReorderBuffer = null;
            _explicitReceiveWait = null;
            _appliedReceiveWait = ReceiveRepairWait;
            _fecReceiveBuffer?.SetRepairWait(_appliedReceiveWait);
        }

        public bool UseBuffer()
        {
            return RTPReorderBuffer != null;
        }

        public RTPReorderBuffer GetBuffer()
        {
            return RTPReorderBuffer;
        }

        public void SetSecurityContext(ProtectRtpPacket protectRtp, ProtectRtpPacket unprotectRtp, ProtectRtpPacket protectRtcp, ProtectRtpPacket unprotectRtcp)
        {
            if (SecureContext != null)
            {
                logger.LogTrace("Tried adding new SecureContext for media type {MediaType}, but one already existed", MediaType);
            }

            SecureContext = new SecureContext(protectRtp, unprotectRtp, protectRtcp, unprotectRtcp);
            _resendBuffer?.Clear();

            DispatchPendingPackages();
        }

        public SecureContext GetSecurityContext()
        {
            return SecureContext;
        }

        public bool IsSecurityContextReady()
        {
            return SecureContext != null;
        }

        /// <summary>
        /// Whether this stream's media has to be SRTP: always with DTLS-SRTP or mandatory SDES, and
        /// with best-effort SDES unless the offer and answer settled on plain RTP.
        /// </summary>
        public bool RequiresSecureContext
        {
            get => RtpSessionConfig.IsSecure || RtpSessionConfig.UseSdpCryptoNegotiation ||
                (RtpSessionConfig.UseSdpCryptoBestEffort && !IsPlainRtpAgreed);
        }

        /// <summary>
        /// Whether received media has to wait for this stream's SRTP keys. The session holds back
        /// everything it receives while any stream waits, so with SDES only a stream that can
        /// carry media does: one with a local track that isn't inactive (without one we answer the
        /// far end's m-line with port 0, and a far end that declines ours makes it inactive), and
        /// something to wait for, our offer with crypto or the far end's description of the stream
        /// (not a local track the far end never offered). Otherwise, say, an audio-only session
        /// answering an audio and video offer never received any audio. With DTLS-SRTP the keys
        /// come from the handshake, so a stream waits as soon as it's secure.
        /// A stream with no RTP channel of its own (not multiplexed) doesn't wait either: we
        /// answer its m-line with port 0, so it carries nothing. It can still have a local track
        /// that isn't inactive: one made for an m-line we declined, then set send and receive by
        /// a later re-INVITE (the user agent sets each stream's direction from the offer). Its
        /// wait held back the call's audio, e.g. after a far end put the call on hold with video
        /// added, which we declined, and took it off hold again.
        /// </summary>
        internal bool IsAwaitingSecureContext
        {
            get => RequiresSecureContext && !IsSecurityContextReady() &&
                (!RtpSessionConfig.UsesSdpCrypto ||
                    (LocalTrack != null && LocalTrack.StreamStatus != MediaStreamStatusEnum.Inactive && (RemoteTrack != null || SrtpHandler != null) &&
                        (RtpSessionConfig.IsMediaMultiplexed || HasRtpChannel())));
        }

        /// <summary>
        /// Best-effort SDES: the stream's media is plain RTP, dropping any keys from before (a
        /// re-offer without crypto on an SRTP call).
        /// </summary>
        internal void UsePlainRtp()
        {
            if (!IsPlainRtpAgreed && SecureContext != null)
            {
                logger.LogDebug("{MediaType} stream {Index} changing from SRTP to plain RTP.", MediaType, Index);
            }
            IsPlainRtpAgreed = true;
            UsesSecureProfile = false;
            SecureContext = null;
            SrtpHandler = null;
            ClearPendingPackages();
        }

        /// <summary>
        /// Best-effort SDES: the stream's media is to be SRTP (an offer or answer with crypto).
        /// </summary>
        internal void UseSrtp()
        {
            IsPlainRtpAgreed = false;
        }

        /// <summary>
        /// Decrypts a received packet in place.
        /// </summary>
        /// <param name="length">The length of the decrypted packet, which is at the start of the buffer.</param>
        private bool UnprotectBuffer(byte[] buffer, out int length)
        {
            length = buffer.Length;

            if (SecureContext != null)
            {
                var unprotectRtpPacket = SecureContext.UnprotectRtpPacket;

                int res = unprotectRtpPacket(buffer, buffer.Length, out length);

                if (res == 0)
                {
                    return true;
                }
                else
                {
                    SrtpErrors.Record(res);
                    logger.LogWarning("SRTP unprotect failed for {MediaType}, result {Result}.", MediaType, res);
                }
            }
            return false;
        }

        /// <summary>
        /// Gets a received packet, decrypted if the stream is secure. The packet refers to <paramref name="buf"/>
        /// rather than copying its payload.
        /// </summary>
        /// <param name="buf">The packet as received. Decrypted in place.</param>
        /// <param name="header">The header parsed from <paramref name="buf"/> as received. The packet gets this same
        /// header unless it does not describe the whole of the decrypted packet, when it is parsed again.</param>
        public bool EnsureBufferUnprotected(byte[] buf, RTPHeader header, out RTPPacket packet)
        {
            int length = buf.Length;

            if (RequiresSecureContext && !UnprotectBuffer(buf, out length))
            {
                packet = null;
                return false;
            }

            if (RequiresSecureContext || header.Length + header.PayloadSize != length)
            {
                header = new RTPHeader(buf.AsSpan(0, length)) { ReceivedTime = header.ReceivedTime };
            }

            packet = new RTPPacket(header, new ArraySegment<byte>(buf, header.Length, header.PayloadSize));
            return true;
        }

        /// <summary>The stream's SDES handler, or null if it has none. Doesn't create one.</summary>
        internal SrtpHandler CurrentSrtpHandler => SrtpHandler;

        public SrtpHandler GetOrCreateSrtpHandler()
        {
            if (SrtpHandler == null)
            {
                SrtpHandler = new SrtpHandler();
            }
            return SrtpHandler;
        }

        public void AddRtpChannel(RTPChannel rtpChannel)
        {
            this.rtpChannel = rtpChannel;
        }

        public bool HasRtpChannel()
        {
            return rtpChannel != null;
        }

        public RTPChannel GetRTPChannel()
        {
            return rtpChannel;
        }

        /// <summary>
        /// Gets the track's timestamp ready for a frame about to be sent. For a frame sent with a duration based
        /// method (<paramref name="rtpTimestamp"/> null) it is moved on past any pause in sending, so that the
        /// frame's timestamp agrees with the sender reports, see <see cref="RtpSendTimeline"/>. A frame sent with an
        /// explicit timestamp is timed by the application, and the timeline starts again after it.
        /// </summary>
        /// <param name="rtpTimestamp">The explicit timestamp the frame is being sent with, or null.</param>
        /// <remarks>
        /// A frame sent with its capture time goes on the timeline at that time, and the sender reports pair its
        /// timestamp with that time rather than the time it's sent. A video frame's timestamp then follows from its
        /// capture time, see <see cref="RtpSendTimeline"/>.
        /// </remarks>
        private protected void PrepareSendTimestamp(uint? rtpTimestamp)
        {
            var rtcpSession = RtcpSession;
            var localTrack = LocalTrack;

            if (rtpTimestamp.HasValue || rtcpSession == null || localTrack == null)
            {
                _sendTimeline.Reset();
                _sentFrameTimes.Clear();
                return;
            }

            var clock = rtcpSession.Clock;
            double now = clock.ElapsedSeconds;
            int clockRate = rtcpSession.PayloadSampleRateHz;
            var captureTimestamp = _sendingCaptureTimestamp;
            double sampledAt = now;

            if (captureTimestamp.HasValue)
            {
                // A frame can't have been captured after it's sent.
                sampledAt = Math.Min(clock.GetElapsedSeconds(captureTimestamp.Value), now);

                localTrack.Timestamp = MediaType == SDPMediaTypesEnum.video
                    ? _sendTimeline.GetTimestampFromCaptureTime(localTrack.Timestamp, sampledAt, clockRate)
                    : _sendTimeline.GetTimestamp(localTrack.Timestamp, sampledAt, clockRate);
            }
            else
            {
                localTrack.Timestamp = _sendTimeline.GetTimestamp(localTrack.Timestamp, now, clockRate);
            }

            _sentFrameTimes.FramePrepared(localTrack.Timestamp, clock.ToNtp(sampledAt), captureTimestamp.HasValue);
        }

        /// <summary>
        /// When the media of a packet about to be sent was captured, for the sender reports to pair its timestamp
        /// with, if the frame it belongs to is being sent with its capture time. Null otherwise, to pair it with the
        /// time it's sent: also for a DTMF event sent later at the timestamp where the frame ended.
        /// </summary>
        /// <param name="timestamp">The packet's RTP timestamp.</param>
        private ulong? GetCaptureTimeOfPacket(uint timestamp) =>
            _sendingCaptureTimestamp.HasValue ? _sentFrameTimes.GetCaptureTimeOfPacket(timestamp, RtcpSession?.PayloadSampleRateHz ?? 0) : null;

        protected bool CheckIfCanSendRtpRaw()
        {
            if (IsClosed)
            {
                ReportSendOnClosedStream();
                return false;
            }

            if (LocalTrack == null)
            {
                logger.LogWarning("SendRtpRaw was called for a {MediaType} packet on an RTP session without a local track.", MediaType);
                return false;
            }

            var streamStatus = LocalTrack.StreamStatus;
            if ((streamStatus == MediaStreamStatusEnum.RecvOnly) || (streamStatus == MediaStreamStatusEnum.Inactive))
            {
                // Reported once for each time the track stops sending, not for every frame: an
                // application that goes on sending to a call answered recvonly, or a call on hold,
                // would otherwise fill the log at the media frame rate.
                if (_reportedUnsendableStatus != (int)streamStatus)
                {
                    _reportedUnsendableStatus = (int)streamStatus;
                    logger.LogWarning("SendRtpRaw was called for a {MediaType} packet on an RTP session with a Stream Status set to {StreamStatus}. Sends are dropped, without logging again, until it changes.", MediaType, streamStatus);
                }
                return false;
            }

            if (_reportedUnsendableStatus != -1)
            {
                _reportedUnsendableStatus = -1;
            }

            if (RequiresSecureContext && SecureContext?.ProtectRtpPacket == null)
            {
                logger.LogWarning("SendRtpPacket cannot be called on a secure session before calling SetSecurityContext.");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Reports a send that was dropped because the stream is closed.
        /// </summary>
        /// <remarks>
        /// Closing is a normal lifecycle event and a media source cannot be stopped synchronously
        /// with it. Close sets IsClosed and raises its events on the closing thread while the
        /// source is still producing samples on its own, so a short tail of sends afterwards is
        /// expected and says nothing is wrong. Sends still arriving well after the close are a
        /// different thing: the source was never stopped, which is an application bug worth
        /// reporting because it holds on to a capture device and burns CPU encoding frames that
        /// are thrown away.
        ///
        /// So the first drop is logged once at debug and the rest of the tail is silent. Past
        /// <seealso cref="CLOSED_SEND_GRACE_PERIOD_MS"/> a warning is raised instead, rate limited
        /// to one every <seealso cref="CLOSED_SEND_WARNING_INTERVAL_MS"/> and carrying the running
        /// total so the scale of the leak is obvious.
        /// </remarks>
        private void ReportSendOnClosedStream()
        {
            long sendCount = Interlocked.Increment(ref _sendsAfterClose);

            if (sendCount == 1)
            {
                logger.LogDebug("RTP packet for {MediaType} not sent, the RTP session is closed.", MediaType);
                return;
            }

            // Gate the clock behind a cheap counter, this runs at the media frame rate.
            if (sendCount % CLOSED_SEND_CLOCK_CHECK_INTERVAL != 0)
            {
                return;
            }

            long closedAtTicks = Interlocked.Read(ref _closedAtTicks);

            if (closedAtTicks == 0)
            {
                // Re-opened underneath us, nothing meaningful to measure against.
                return;
            }

            long nowTicks = DateTime.Now.Ticks;
            long sinceClosedTicks = nowTicks - closedAtTicks;

            if (sinceClosedTicks < CLOSED_SEND_GRACE_PERIOD_MS * TimeSpan.TicksPerMillisecond)
            {
                // Still the expected shutdown tail.
                return;
            }

            long lastWarningTicks = Interlocked.Read(ref _lastClosedSendWarningTicks);

            if (lastWarningTicks != 0 &&
                (nowTicks - lastWarningTicks) < CLOSED_SEND_WARNING_INTERVAL_MS * TimeSpan.TicksPerMillisecond)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _lastClosedSendWarningTicks, nowTicks, lastWarningTicks) != lastWarningTicks)
            {
                // Another thread is reporting this round.
                return;
            }

            logger.LogWarning("{SendCount} {MediaType} packets have been sent on the RTP session in the {SecondsSinceClosed:0.##}s since it closed, the media source does not appear to have been stopped.",
                sendCount, MediaType, new TimeSpan(sinceClosedTicks).TotalSeconds);
        }

        protected void SendRtpRaw(ArraySegment<byte> data, uint timestamp, int markerBit, int payloadType, Boolean checkDone, ushort? seqNum = null)
        {
            if (HasRtpChannel() && (checkDone || CheckIfCanSendRtpRaw()))
            {
                ProtectRtpPacket protectRtpPacket = SecureContext?.ProtectRtpPacket;
                ushort assignedSeqNum = seqNum ?? LocalTrack.GetNextSeqNum();

                RTPPacket rtpPacket = new RTPPacket(CreateSendHeader(assignedSeqNum, timestamp, markerBit, payloadType), data);

                if (seqNum == null && FecEncoder != null && FecEncoder.IsActive)
                {
                    SendRtpRawWithFec(rtpPacket, data, protectRtpPacket);
                    return;
                }

                SendFinalizedRtpPacket(rtpPacket, protectRtpPacket);
            }
        }

        /// <summary>
        /// Sends one RTP packet whose payload is a small payload header, such as a VP8 payload descriptor, followed by
        /// a slice of an encoded frame. The packet is built directly in the rented buffer handed to the transport, so
        /// the payload is copied exactly once, from the caller's frame into that buffer, and nothing is allocated for a
        /// packet without header extensions.
        /// </summary>
        /// <param name="payloadHeader">The bytes that start the RTP payload. Can be empty.</param>
        /// <param name="payloadData">The rest of the RTP payload. Only read during the call.</param>
        /// <param name="timestamp">The timestamp to set on the RTP header.</param>
        /// <param name="markerBit">The value to set on the RTP header marker bit.</param>
        /// <param name="payloadType">The payload ID to set in the RTP header.</param>
        /// <remarks>
        /// The packet produced is identical to the one the <see cref="ArraySegment{T}"/> overload produces for the
        /// concatenated payload, and the caller must have done the same checks (<see cref="CheckIfCanSendRtpRaw"/>).
        /// Neither <paramref name="payloadHeader"/> nor <paramref name="payloadData"/> is referenced once this returns.
        /// </remarks>
        private protected void SendRtpRaw(ReadOnlySpan<byte> payloadHeader, ReadOnlySpan<byte> payloadData, uint timestamp, int markerBit, int payloadType)
        {
            if (FecEncoder != null && FecEncoder.IsActive)
            {
                // The FEC encoder keeps each media packet, payload included, until the protection group it is part of
                // is complete, so with FEC on the payload has to have an array of its own.
                var payload = new byte[payloadHeader.Length + payloadData.Length];
                payloadHeader.CopyTo(payload);
                payloadData.CopyTo(payload.AsSpan(payloadHeader.Length));
                SendRtpRaw(payload, timestamp, markerBit, payloadType, true);
                return;
            }

            if (HasRtpChannel())
            {
                ProtectRtpPacket protectRtpPacket = SecureContext?.ProtectRtpPacket;
                ushort sequenceNumber = LocalTrack.GetNextSeqNum();

                // Telephony audio negotiates no header extensions, and then the header needs no object.
                RTPHeader header = HasSendHeaderExtensions ? CreateSendHeader(sequenceNumber, timestamp, markerBit, payloadType) : null;

                int headerLength = header?.Length ?? RTPHeader.MIN_HEADER_LEN;
                int payloadLength = payloadHeader.Length + payloadData.Length;

                byte[] rtpBuffer = ArrayPool<byte>.Shared.Rent(headerLength + payloadLength + RTPSession.SRTP_MAX_PREFIX_LENGTH);
                if (header != null)
                {
                    header.WriteTo(rtpBuffer);
                }
                else
                {
                    RTPHeader.WriteMinimal(rtpBuffer, markerBit, payloadType, sequenceNumber, timestamp, LocalTrack.Ssrc);
                }
                payloadHeader.CopyTo(rtpBuffer.AsSpan(headerLength));
                payloadData.CopyTo(rtpBuffer.AsSpan(headerLength + payloadHeader.Length));

                SendRtpBuffer(rtpBuffer, headerLength + payloadLength, sequenceNumber, timestamp, (uint)payloadLength, protectRtpPacket);
            }
        }

        private bool HasSendHeaderExtensions => _sendMidExtension != null || LocalTrack.HeaderExtensions?.Count > 0;

        /// <summary>
        /// Creates the header for a packet sent on this stream, including the header extensions negotiated for the
        /// local track.
        /// </summary>
        private RTPHeader CreateSendHeader(ushort sequenceNumber, uint timestamp, int markerBit, int payloadType)
        {
            var header = new RTPHeader(sequenceNumber, timestamp, LocalTrack.Ssrc)
            {
                MarkerBit = markerBit,
                PayloadType = payloadType
            };

            /*  https://datatracker.ietf.org/doc/html/rfc5285#section-4.2

                An example header extension, with three extension elements, some
                padding, and including the required RTP fields, follows:

                0                   1                   2                   3
                0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
                +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
                |       0xBE    |    0xDE       |           length=3            |
                +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
                |  ID   | L=0   |     data      |  ID   |  L=1  |   data...     |
                +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
                |     ...data   |    0 (pad)    |    0 (pad)    |  ID   | L=3   |
                +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
                |                          data                                 |
                +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
            */
            var midElement = GetMidElementToSend();
            var transportWideCCElement = GetTransportWideCCElementToSend();

            if (midElement != null || transportWideCCElement != null || LocalTrack?.HeaderExtensions?.Values.Count > 0)
            {
                // The marshalled extensions are concatenated in dictionary order, after the MID if it's sent, and zero
                // padded to a 4 byte boundary. They are gathered first and copied once into the padded result. Extensions
                // with nothing to send are left out. The transport-wide sequence number goes in the local track's
                // extension's place if it has one, otherwise last.
                byte[] firstPart = midElement;
                List<byte[]> moreParts = null;
                int totalLength = midElement?.Length ?? 0;

                foreach (var ext in (LocalTrack.HeaderExtensions ?? NoHeaderExtensions).Values)
                {
                    // We support up to 14 extensions .... Not clear at all how to manage more ...
                    if ((ext.Id < 1) || (ext.Id > 14))
                    {
                        continue;
                    }

                    // The negotiated MID is already in, from the m= section rather than the track.
                    if (midElement != null && ext is SdesMidExtension)
                    {
                        continue;
                    }

                    // Each packet takes the next transport-wide sequence number, not the extension's own value, and the
                    // capture time is the frame's.
                    var extPayLoad = ext is TransportWideCCExtension ? transportWideCCElement
                        : ext is AbsCaptureTimeExtension ? _sentFrameTimes.GetAbsCaptureTimeElement(ext.Id, timestamp, RtcpSession?.PayloadSampleRateHz ?? 0)
                        : ext.Marshal();
                    if (ext is TransportWideCCExtension)
                    {
                        transportWideCCElement = null;
                    }

                    if (extPayLoad == null || extPayLoad.Length == 0)
                    {
                        continue;
                    }

                    if (firstPart == null)
                    {
                        firstPart = extPayLoad;
                    }
                    else
                    {
                        (moreParts ??= new List<byte[]>()).Add(extPayLoad);
                    }

                    totalLength += extPayLoad.Length;
                }

                if (transportWideCCElement != null)
                {
                    if (firstPart == null)
                    {
                        firstPart = transportWideCCElement;
                    }
                    else
                    {
                        (moreParts ??= new List<byte[]>()).Add(transportWideCCElement);
                    }

                    totalLength += transportWideCCElement.Length;
                }

                if (totalLength > 0)
                {
                    // Need to round to 4 bytes boundaries
                    int paddedLength = (totalLength + 3) & ~3;

                    byte[] payload;
                    if (moreParts == null && paddedLength == totalLength)
                    {
                        // A single extension already on a 4 byte boundary is used as it is.
                        payload = firstPart;
                    }
                    else
                    {
                        payload = new byte[paddedLength];
                        int offset = 0;
                        Buffer.BlockCopy(firstPart, 0, payload, 0, firstPart.Length);
                        offset += firstPart.Length;

                        if (moreParts != null)
                        {
                            foreach (var part in moreParts)
                            {
                                Buffer.BlockCopy(part, 0, payload, offset, part.Length);
                                offset += part.Length;
                            }
                        }
                    }

                    header.HeaderExtensionFlag = 1; // We have at least one extension
                    header.ExtensionLength = (ushort)(payload.Length / 4);  // payload length / 4
                    header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE; // We support up to 14 extensions .... Not clear at all how to manage more ...
                    header.ExtensionPayload = payload;
                }
            }
            else
            {
                header.HeaderExtensionFlag = 0;
            }

            return header;
        }

        private void SendFinalizedRtpPacket(RTPPacket rtpPacket, ProtectRtpPacket protectRtpPacket)
        {
            int length = rtpPacket.Length;
            byte[] rtpBuffer = ArrayPool<byte>.Shared.Rent(length + RTPSession.SRTP_MAX_PREFIX_LENGTH);
            rtpPacket.WriteTo(rtpBuffer);

            SendRtpBuffer(rtpBuffer, length, rtpPacket.Header.SequenceNumber, rtpPacket.Header.Timestamp, rtpPacket.GetPayloadLength(), protectRtpPacket);
        }

        /// <summary>
        /// Applies SRTP protection, if any, to a serialised RTP packet, hands it to the transport and records the send.
        /// </summary>
        /// <param name="rtpBuffer">A buffer rented from the shared array pool, with the serialised packet at its start
        /// and at least <see cref="RTPSession.SRTP_MAX_PREFIX_LENGTH"/> spare bytes after it. It belongs to this method
        /// from the call on: the transport may still be sending it after this returns.</param>
        /// <param name="length">The length of the serialised packet.</param>
        private void SendRtpBuffer(byte[] rtpBuffer, int length, ushort sequenceNumber, uint timestamp, uint payloadLength, ProtectRtpPacket protectRtpPacket)
        {
            if (protectRtpPacket != null)
            {
                int rtperr = protectRtpPacket(rtpBuffer, length, out length);

                if (rtperr != 0)
                {
                    logger.LogError("SendRTPPacket protection failed, result {RtpError}.", rtperr);
                    FecMetrics.RecordTransportError();
                    ArrayPool<byte>.Shared.Return(rtpBuffer);
                    return;
                }
            }

            try
            {
                var resendBuffer = _resendBuffer;
                if (resendBuffer == null && !IsUsingRelayEndPoint)
                {
                    // Before it's sent: the buffer isn't ours afterwards.
                    _packetCounter?.RecordSent(rtpBuffer.AsSpan(0, length));
                    rtpChannel.SendRented(DestinationEndPoint, rtpBuffer, length);
                }
                else
                {
                    // A packet that is kept to be sent again, or wrapped for a relay, needs an array of its own.
                    byte[] packet = rtpBuffer.AsSpan(0, length).ToArray();
                    ArrayPool<byte>.Shared.Return(rtpBuffer);
                    resendBuffer?.Add(sequenceNumber, packet, payloadLength, ResendClock.Elapsed);
                    SendOnRtpChannel(packet);
                }

                RtcpSession?.RecordRtpPacketSend(sequenceNumber, timestamp, payloadLength, GetCaptureTimeOfPacket(timestamp));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Exception sending RTP packet on {MediaType}.", MediaType);
                FecMetrics.RecordTransportError();
            }
        }

        private void SendOnRtpChannel(byte[] rtpBuffer)
        {
            _packetCounter?.RecordSent(rtpBuffer);

            if (IsUsingRelayEndPoint)
            {
                rtpChannel.SendRelay(RTPChannelSocketsEnum.RTP, DestinationEndPoint, rtpBuffer, RtpRelayEndPoint.RelayServerEndPoint);
            }
            else
            {
                rtpChannel.Send(RTPChannelSocketsEnum.RTP, DestinationEndPoint, rtpBuffer);
            }
        }

        /// <summary>
        /// Keeps the packets sent on this stream to send again if generic NACK (RFC 4585) was negotiated.
        /// </summary>
        /// <param name="capabilities">The negotiated formats for this stream.</param>
        internal void ConfigureResendBuffer(List<SDPAudioVideoMediaFormat> capabilities)
        {
            bool genericNackNegotiated = capabilities?.Any(format => format.SupportedRtcpFeedbackMessages.Contains(
                SDPAudioVideoMediaFormat.RTCP_FEEDBACK_NACK, StringComparer.OrdinalIgnoreCase)) == true;
            _resendBuffer = genericNackNegotiated ? _resendBuffer ?? new RtpPacketResendBuffer() : null;
        }

        /// <summary>
        /// Sends again, unchanged, the packets a generic NACK (RFC 4585) from the remote party reports lost,
        /// unless this stream may not send.
        /// </summary>
        internal void ResendLostPackets(RTCPFeedback nack)
        {
            if (!HasRtpChannel() || !CheckIfCanSendRtpRaw())
            {
                return;
            }

            var resendBuffer = _resendBuffer;
            var now = ResendClock.Elapsed;
            var minResendInterval = (RtcpSession?.RoundTripTime ?? TimeSpan.Zero) + ResendInFlightMargin;
            List<ushort> notKept = null;

            RetransmissionMetrics.RecordNack(nack.LostSequenceNumbers.Count);

            foreach (ushort sequenceNumber in nack.LostSequenceNumbers)
            {
                byte[] packet = null;
                uint payloadLength = 0;
                var claim = resendBuffer == null
                    ? RtpPacketResendBuffer.ClaimResult.NotKept
                    : resendBuffer.ClaimForResend(sequenceNumber, now, minResendInterval, out packet, out payloadLength);

                switch (claim)
                {
                case RtpPacketResendBuffer.ClaimResult.Claimed:
                    try
                    {
                        SendOnRtpChannel(packet);
                        RtcpSession?.RecordRtpPacketResend(payloadLength);
                        RetransmissionMetrics.RecordRetransmission(packet.Length);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Exception sending RTP packet again on {MediaType}.", MediaType);
                        FecMetrics.RecordTransportError();
                    }
                    break;

                case RtpPacketResendBuffer.ClaimResult.RecentlyResent:
                    RetransmissionMetrics.RecordSuppressed();
                    break;

                case RtpPacketResendBuffer.ClaimResult.OverBudget:
                    RetransmissionMetrics.RecordOverBudget();
                    break;

                default:
                    RetransmissionMetrics.RecordNotKept();
                    (notKept ??= new List<ushort>()).Add(sequenceNumber);
                    break;
                }
            }

            OnNackReceived?.Invoke(nack.LostSequenceNumbers, (IReadOnlyList<ushort>)notKept ?? Array.Empty<ushort>());
        }

        private void SendRtpRawWithFec(RTPPacket primaryPacket, ArraySegment<byte> data, ProtectRtpPacket protectRtpPacket)
        {
            // 1. Add canonical media packet to FEC encoder
            FecEncoder.AddMediaPacket(primaryPacket, () => LocalTrack.GetNextSeqNum(), out var repairPackets);

            // 2. Wrap primary packet in RFC 2198 RED format for transmission
            byte[] rawMediaBytes = data.ToArray();
            byte[] redPayload = RtpUlpfecEncoder.WrapInRed(rawMediaBytes, (byte)primaryPacket.Header.PayloadType);

            RTPPacket redMediaPacket = new RTPPacket(
                new RTPHeader(primaryPacket.Header.SequenceNumber, primaryPacket.Header.Timestamp, primaryPacket.Header.SyncSource),
                new ArraySegment<byte>(redPayload));
            redMediaPacket.Header.MarkerBit = primaryPacket.Header.MarkerBit;
            redMediaPacket.Header.PayloadType = FecEncoder.RedPayloadType;

            redMediaPacket.Header.HeaderExtensionFlag = primaryPacket.Header.HeaderExtensionFlag;
            redMediaPacket.Header.ExtensionProfile = primaryPacket.Header.ExtensionProfile;
            redMediaPacket.Header.ExtensionLength = primaryPacket.Header.ExtensionLength;
            redMediaPacket.Header.ExtensionPayload = primaryPacket.Header.ExtensionPayload;

            SendFinalizedRtpPacket(redMediaPacket, protectRtpPacket);
            FecMetrics.RecordMediaPacket(redPayload.Length);

            // 3. Send any generated repair packets
            if (repairPackets != null && repairPackets.Count > 0)
            {
                foreach (var repairPkt in repairPackets)
                {
                    FecMetrics.RecordRepairGenerated();
                    SendFinalizedRtpPacket(repairPkt, protectRtpPacket);
                    FecMetrics.RecordRepairSent((int)repairPkt.GetPayloadLength());
                }
            }
        }

        protected void SendRtpRaw(byte[] data, uint timestamp, int markerBit, int payloadType, Boolean checkDone, ushort? seqNum = null)
        {
            SendRtpRaw(new ArraySegment<byte>(data), timestamp, markerBit, payloadType, checkDone, seqNum);
        }

        /// <summary>
        /// To set a new value to a RTP Header extension.
        /// 
        /// According the extension the Object expected as value is different - check on each extension
        /// </summary>
        /// <param name="uri">The URI of the extension to use</param>
        /// <param name="value">Object to set on the extension (check extension to know object type) </param>
        public void SetRtpHeaderExtensionValue(String uri, Object value)
        {
            try
            {
                var ext = FindLocalHeaderExtension(uri);
                if (ext != null)
                {
                    switch (uri)
                    {
                        case CVOExtension.RTP_HEADER_EXTENSION_URI:
                            if (ext is CVOExtension cvoExtension)
                            {
                                cvoExtension.Set(value);
                            }
                            break;

                        case AudioLevelExtension.RTP_HEADER_EXTENSION_URI:
                            if (ext is AudioLevelExtension audioLevelExtension)
                            {
                                audioLevelExtension.Set(value);
                            }
                            break;

                        // Nothing to set: each packet takes the next transport-wide sequence number when it's sent.
                        case TransportWideCCExtension.RTP_HEADER_EXTENSION_URI:
                            break;

                        // Not necessary to set something in AbsSendTimeExtension - just to be coherent here
                        case AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI:
                            if (ext is AbsSendTimeExtension absSendTimeExtension)
                            {
                                absSendTimeExtension.Set(value);
                            }
                            break;
                    }
                }
            }
            catch
            {

            }
        }

        /// <summary>
        /// Starts or stops sending the MID header extension (RFC 9143 Section 15.2), from
        /// <see cref="MediaID"/> and the MID header extension in the remote description. Only for
        /// sessions whose own offers and answers include the extension wherever it is negotiated.
        /// </summary>
        /// <remarks>
        /// The extension is sent until an RTCP reception report for the local SSRC is received, and
        /// again when the local SSRC changes, as RFC 9143 Section 15 asks for it at the start of a
        /// stream and when the SSRC changes. The SSRC is also signalled with a=ssrc.
        /// </remarks>
        internal void UpdateMidHeaderExtension()
        {
            int id = RemoteMidHeaderExtensionId;
            string mid = MediaID;

            if (id == 0 || mid == null)
            {
                _sendMidExtension = null;
                return;
            }

            if (!SdesMidExtension.CanMarshal(id, mid))
            {
                logger.LogWarning("The MID header extension won't be sent for {MediaType} m= section {Mid}: the ID {Id} or the MID doesn't fit a one-byte header extension.", MediaType, mid, id);
                _sendMidExtension = null;
                return;
            }

            var current = _sendMidExtension;
            if (current != null && current.Id == id && current.Mid == mid)
            {
                return;
            }

            var midExtension = new SdesMidExtension(id);
            midExtension.Set(mid);
            _isMidAcknowledged = false;
            _sendMidExtension = midExtension;
        }

        /// <summary>
        /// Records an RTCP reception report from the remote party for an SSRC matching this stream.
        /// Once one covers the local SSRC, the MID header extension is no longer needed on its packets.
        /// </summary>
        /// <param name="ssrc">The SSRC the reception report is for.</param>
        internal void OnReceptionReport(uint ssrc)
        {
            var localTrack = LocalTrack;
            if (localTrack == null || localTrack.Ssrc != ssrc || (_isMidAcknowledged && _midAcknowledgedSsrc == ssrc))
            {
                return;
            }

            _midAcknowledgedSsrc = ssrc;
            _isMidAcknowledged = true;

            if (_sendMidExtension != null)
            {
                logger.LogDebug("RTCP reception report received for {MediaType} SSRC {Ssrc}, the MID header extension is no longer sent.", MediaType, ssrc);
            }
        }

        /// <summary>
        /// The MID header extension element for the next packet, or null if it isn't needed.
        /// </summary>
        private byte[] GetMidElementToSend()
        {
            var midExtension = _sendMidExtension;
            if (midExtension == null || (_isMidAcknowledged && _midAcknowledgedSsrc == LocalTrack?.Ssrc))
            {
                return null;
            }

            return midExtension.Marshal();
        }

        /// <summary>
        /// The first of the local track's header extensions with the given URI, or null. Called for every packet sent,
        /// so it loops over the extensions directly instead of using LINQ, which allocated a closure and an enumerator
        /// each time.
        /// </summary>
        private RTPHeaderExtension FindLocalHeaderExtension(string uri)
        {
            var headerExtensions = LocalTrack?.HeaderExtensions;

            if (headerExtensions != null)
            {
                foreach (var ext in headerExtensions.Values)
                {
                    if (ext.Uri == uri)
                    {
                        return ext;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Allows additional control for sending raw RTP payloads. No framing or other processing is carried out.
        /// </summary>
        /// <param name="data">The RTP packet payload.</param>
        /// <param name="timestamp">The timestamp to set on the RTP header.</param>
        /// <param name="markerBit">The value to set on the RTP header marker bit, should be 0 or 1.</param>
        /// <param name="payloadType">The payload ID to set in the RTP header.</param>
        /// <param name="seqNum"> The RTP sequence number </param>
        public void SendRtpRaw(byte[] data, uint timestamp, int markerBit, int payloadType, ushort seqNum)
        {
            SendRtpRaw(data, timestamp, markerBit, payloadType, false, seqNum);
        }

        /// <summary>
        /// Allows additional control for sending raw RTP payloads. No framing or other processing is carried out.
        /// </summary>
        /// <param name="data">The RTP packet payload.</param>
        /// <param name="timestamp">The timestamp to set on the RTP header.</param>
        /// <param name="markerBit">The value to set on the RTP header marker bit, should be 0 or 1.</param>
        /// <param name="payloadType">The payload ID to set in the RTP header.</param>
        public void SendRtpRaw(byte[] data, uint timestamp, int markerBit, int payloadType)
        {
            SendRtpRaw(data, timestamp, markerBit, payloadType, false);
        }

        /// <summary>
        /// Allows additional control for sending raw RTCP payloads
        /// </summary>
        /// <param name="rtcpBytes">Raw RTCP report data to send.</param>
        public void SendRtcpRaw(byte[] rtcpBytes)
        {
            if (SendRtcpReport(rtcpBytes))
            {
                RTCPCompoundPacket rtcpCompoundPacket = null;
                try
                {
                    rtcpCompoundPacket = new RTCPCompoundPacket(rtcpBytes);
                }
                catch (Exception excp)
                {
                    logger.LogWarning("Can't create RTCPCompoundPacket from the provided RTCP bytes. {Message}", excp.Message);
                }

                if (rtcpCompoundPacket != null)
                {
                    OnSendReportByIndex?.Invoke(Index, MediaType, rtcpCompoundPacket);
                }
            }
        }

        /// <summary>
        /// Sends the RTCP report to the remote call party.
        /// </summary>
        /// <param name="reportBuffer">The serialised RTCP report to send.</param>
        /// <returns>True if report was sent</returns>
        private bool SendRtcpReport(byte[] reportBuffer)
        {
            if (RequiresSecureContext && !IsSecurityContextReady())
            {
                logger.LogWarning("SendRtcpReport cannot be called on a secure session before calling SetSecurityContext.");
                return false;
            }
            else if (HasRtpChannel() && ControlDestinationEndPoint != null)
            {
                //logger.LogDebug("SendRtcpReport: {ReportBytes}", reportBytes.HexStr());

                var protectRtcpPacket = SecureContext?.ProtectRtcpPacket;

                if (protectRtcpPacket == null)
                {
                    logger.LogDebug("Sending key {MediaType} RTCP packet size {Size} to {EndPoint}.",
                        MediaType, reportBuffer.Length, ControlDestinationEndPoint);

                    SendRtcpOnRtpChannel(reportBuffer);
                }
                else
                {
                    byte[] sendBuffer = new byte[reportBuffer.Length + RTPSession.SRTP_MAX_PREFIX_LENGTH];
                    Buffer.BlockCopy(reportBuffer, 0, sendBuffer, 0, reportBuffer.Length);

                    int rtperr = 0;
                    int outBufLen = 0;

                    rtperr = protectRtcpPacket(sendBuffer, sendBuffer.Length - RTPSession.SRTP_MAX_PREFIX_LENGTH, out outBufLen);

                    if (rtperr != 0)
                    {
                        //logger.LogWarning("SRTP RTCP packet protection failed, result {RtpError}.", rtperr);
                    }
                    else
                    {

                        //logger.LogDebug("Sending key {MediaType} RTCP packet size {Size} to {EndPoint}.",
                        //    MediaType, outBufLen, ControlDestinationEndPoint);

                        SendRtcpOnRtpChannel(sendBuffer.AsSpan(0, outBufLen).ToArray());
                    }
                }
            }

            return true;
        }

        private void SendRtcpOnRtpChannel(byte[] rtcpBuffer)
        {
            if (IsUsingRelayEndPoint)
            {
                // The allocation belongs to the RTP socket, so RTCP goes from that one even if it has its own. It still
                // goes to the remote party's RTCP port: only the port it comes from is shared with RTP.
                rtpChannel.SendRelay(RTPChannelSocketsEnum.RTP, ControlDestinationEndPoint, rtcpBuffer, RtpRelayEndPoint.RelayServerEndPoint);
            }
            else
            {
                var sendOnSocket = IsRtcpMultiplexed ? RTPChannelSocketsEnum.RTP : RTPChannelSocketsEnum.Control;
                rtpChannel.Send(sendOnSocket, ControlDestinationEndPoint, rtcpBuffer);
            }
        }

        /// <summary>
        /// Sends the RTCP report to the remote call party.
        /// </summary>
        /// <param name="report">RTCP report to send.</param>
        public void SendRtcpReport(RTCPCompoundPacket report)
        {
            if (RequiresSecureContext && !IsSecurityContextReady() && report.Bye != null)
            {
                // Do nothing. The RTCP BYE gets generated when an RTP session is closed.
                // If that occurs before the connection was able to set up the secure context
                // there's no point trying to send it.
            }
            else
            {
                var reportBytes = report.GetBytes();
                SendRtcpReport(reportBytes);
                OnSendReportByIndex?.Invoke(Index, MediaType, report);
            }
        }

        /// <summary>
        /// Allows sending of RTCP feedback reports.
        /// </summary>
        /// <param name="feedback">The feedback report to send.</param>
        public void SendRtcpFeedback(RTCPFeedback feedback)
        {
            var reportBytes = feedback.GetBytes();
            SendRtcpReport(reportBytes);
        }

        /// <summary>
        /// Allows sending of RTCP TWCC feedback reports.
        /// </summary>
        /// <param name="feedback">The feedback report to send.</param>
        public void SendRtcpTWCCFeedback(RTCPTWCCFeedback feedback)
        {
            var reportBytes = feedback.GetBytes();
            SendRtcpReport(reportBytes);
        }

        public void OnReceiveRTPPacket(RTPHeader hdr, int localPort, IPEndPoint remoteEndPoint, byte[] buffer) =>
            OnReceiveRTPPacket(hdr, localPort, remoteEndPoint, buffer, TransportWideCC.Now);

        /// <summary>
        /// Processes a received RTP packet that arrived at a given time, which for one held until the secure context
        /// was ready is before now.
        /// </summary>
        /// <param name="arrival">When the packet arrived, on <see cref="TransportWideCC.Now"/>, for the transport-wide
        /// congestion control feedback. The sender works out what the path carries from how far apart its packets
        /// arrived, so the time they were held for mustn't count.</param>
        internal void OnReceiveRTPPacket(RTPHeader hdr, int localPort, IPEndPoint remoteEndPoint, byte[] buffer, TimeSpan arrival)
        {
            RTPPacket rtpPacket;
            if (MediaType == SDPMediaTypesEnum.audio &&
                ((NegotiatedRtpEventPayloadID != 0 && hdr.PayloadType == NegotiatedRtpEventPayloadID) ||
                 (OfferedRtpEventPayloadID != 0 && hdr.PayloadType == OfferedRtpEventPayloadID)))
            {
                if (!EnsureBufferUnprotected(buffer, hdr, out rtpPacket))
                {
                    // Cache pending packages to use it later to prevent missing frames
                    // when DTLS was not completed yet as a Server bt already completed as a client
                    if (!AddPendingPackage(hdr, localPort, remoteEndPoint, buffer))
                    {
                        _packetCounter?.RecordUndecrypted(SecureContext != null);
                    }
                    return;
                }

                _packetCounter?.RecordReceived(rtpPacket.Header, buffer.Length);
                RecordTransportWideCCArrival(rtpPacket.Header, arrival);

                // Events share the audio's sequence numbers, so leaving them out would show up as lost packets.
                RtcpSession?.RecordRtpPacketReceived(rtpPacket, isEvent: true);
                RaiseOnRtpEventByIndex(remoteEndPoint, new RTPEvent(rtpPacket.GetPayloadBytes()), rtpPacket.Header);
                return;
            }

            // Set the remote track SSRC so that RTCP reports can match the media type.
            if (RemoteTrack != null && RemoteTrack.Ssrc == 0 && DestinationEndPoint != null && !IsUsingRelayEndPoint)
            {
                bool isValidSource = AdjustRemoteEndPoint(hdr.SyncSource, remoteEndPoint);

                if (isValidSource)
                {
                    logger.LogDebug("Set remote track ({MediaType} - index={Index}) SSRC to {SyncSource} remote RTP endpoint {rtpep}.", MediaType, Index, hdr.SyncSource, remoteEndPoint);
                    RemoteTrack.Ssrc = hdr.SyncSource;
                }
            }

            if (RemoteTrack != null)
            {
                if (FecDecoder == null || RemoteTrack.Ssrc == hdr.SyncSource)
                {
                    LogIfWrongSeqNumber(hdr, RemoteTrack);
                }
            }

            if (!EnsureBufferUnprotected(buffer, hdr, out rtpPacket))
            {
                _packetCounter?.RecordUndecrypted(SecureContext != null);
                return;
            }

            _packetCounter?.RecordReceived(rtpPacket.Header, buffer.Length);

            // Header extensions are read once the packet has passed SRTP authentication, so a forged packet can't
            // raise them (an audio level, say, to show someone talking).
            if (RemoteTrack != null)
            {
                ProcessHeaderExtensions(rtpPacket.Header, remoteEndPoint);
            }

            // Every packet with a transport-wide sequence number is reported to its sender, whatever is done with it
            // next, or the sender takes it as lost.
            RecordTransportWideCCArrival(rtpPacket.Header, arrival);

            // Every packet from the remote party's source takes a sequence number, media, repair or padding alike, so
            // all of them show which are missing.
            RecordPacketForLossFeedback(rtpPacket.Header);

            var format = LocalTrack?.GetFormatForPayloadID(rtpPacket.Header.PayloadType);
            bool isVideo = MediaType == SDPMediaTypesEnum.video;
            bool isRed = isVideo && (rtpPacket.Header.PayloadType == FecDecoder?.RedPayloadType || format?.IsRed == true);
            bool isUlpfec = isVideo && (rtpPacket.Header.PayloadType == FecDecoder?.UlpfecPayloadType || format?.IsUlpfec == true);
            bool isPaddingOnly = rtpPacket.Header.PaddingFlag == 1 && rtpPacket.GetPayloadLength() == 0;

            if (isVideo && _fecReceiveBuffer != null &&
                (FecDecoder != null
                    ? isRed || isUlpfec || isPaddingOnly || format?.IsVideoMediaCodec == true
                    // Held for generic NACK alone: frames whose start can be told, so the buffer knows when they're whole,
                    // and the packets between them that hold places in the sequence.
                    : isRed || isUlpfec || isPaddingOnly || (format?.IsVideoMediaCodec == true && HasFrameStartDetection(format.Value))))
            {
                ReceiveWithFec(remoteEndPoint, rtpPacket, isRed, isUlpfec);
                return;
            }

            if (isPaddingOnly)
            {
                // RFC 3550 section 5.1: all padding, as senders use to probe bandwidth. There's nothing to play.
                RtcpSession?.RecordRtpPacketReceived(rtpPacket);
                return;
            }

            if (isRed)
            {
                RtcpSession?.RecordRtpPacketReceived(rtpPacket);
                if (RtpRedPayload.TryDecode(rtpPacket.GetPayloadBytes(), out _, out var primary))
                {
                    var mediaFormat = LocalTrack?.GetFormatForPayloadID(primary.PayloadType);
                    if (mediaFormat?.IsVideoMediaCodec == true)
                    {
                        var media = CreateRedBlockPacket(rtpPacket.Header, primary);
                        DispatchReceivedMediaPacket(remoteEndPoint, media, mediaFormat.Value);
                    }
                }
                return;
            }
            if (isUlpfec)
            {
                RtcpSession?.RecordRtpPacketReceived(rtpPacket);
                return;
            }
            if (!format.HasValue || format.Value.IsEmpty())
            {
                // Still a sign of life: some gateways send nothing but comfort noise (payload type 13) that was never
                // negotiated while the caller is silent, and the call must not time out then.
                RtcpSession?.RecordRtpPacketReceived(rtpPacket);
                _packetCounter?.RecordUnknownPayloadType();

                // Reported once for each change of payload type, not for every packet.
                if (_reportedUnknownPayloadType != rtpPacket.Header.PayloadType)
                {
                    _reportedUnknownPayloadType = rtpPacket.Header.PayloadType;
                    logger.LogWarning("Received RTP packet with unknown payload type {PayloadType} for {MediaType} stream from {RemoteEndPoint}. Others like it are dropped without logging.",
                        rtpPacket.Header.PayloadType, MediaType, remoteEndPoint);
                }
                return;
            }
            DispatchReceivedMediaPacket(remoteEndPoint, rtpPacket, format.Value);
            RtcpSession?.RecordRtpPacketReceived(rtpPacket);
        }

        private void ReceiveWithFec(IPEndPoint remoteEndPoint, RTPPacket wirePacket, bool isRed, bool isUlpfec)
        {
            var media = new List<RTPPacket>();
            var protectedSequences = new List<ushort>();
            bool repairOnly = isUlpfec;
            RtpFecReceiveBuffer receiver;
            List<RTPPacket> recoveredMedia = null;
            lock (_fecReceiveLock)
            {
                receiver = _fecReceiveBuffer;
                // Without ULPFEC the buffer is only holding frames for packets that generic NACK asked for again.
                var decoder = FecDecoder;
                if (IsClosed || receiver == null) return;
                bool sourceChanged = _fecReceiveSsrc.HasValue && _fecReceiveSsrc.Value != wirePacket.Header.SyncSource;

                // RTCP observes network arrivals, never reconstructed packets or transformed headers.
                if (!sourceChanged) RtcpSession?.RecordRtpPacketReceived(wirePacket);

                // A packet that's all padding (RFC 3550 section 5.1), or a repair packet with no ULPFEC to repair with,
                // holds a place in the active source's sequence, between frames, and is never delivered. Neither can
                // select a new source.
                bool placeOnly = wirePacket.GetPayloadLength() == 0 || (isUlpfec && decoder == null);
                if (placeOnly)
                {
                    if (sourceChanged || !_fecReceiveSsrc.HasValue) return;
                    repairOnly = true;
                }
                else
                {
                    var repairs = new List<RTPPacket>();
                    RTPPacket primaryMedia = null;
                    if (isRed)
                    {
                        if (!RtpRedPayload.TryDecode(wirePacket.GetPayloadBytes(), out var redundant, out var primary)) return;
                        foreach (var block in redundant)
                        {
                            if (block.PayloadType == decoder?.UlpfecPayloadType)
                            {
                                repairs.Add(CreateRedBlockPacket(wirePacket.Header, block));
                            }
                        }
                        repairOnly = primary.PayloadType == decoder?.UlpfecPayloadType;
                        if (repairOnly)
                        {
                            repairs.Add(CreateRedBlockPacket(wirePacket.Header, primary));
                        }
                        else if (LocalTrack?.GetFormatForPayloadID(primary.PayloadType)?.IsVideoMediaCodec == true)
                        {
                            primaryMedia = CreateRedBlockPacket(wirePacket.Header, primary);
                        }
                    }
                    else if (isUlpfec)
                    {
                        repairs.Add(wirePacket);
                    }
                    else
                    {
                        primaryMedia = wirePacket;
                    }

                    if (sourceChanged)
                    {
                        // A primary from an admitted peer selects the next source. Foreign
                        // repairs and malformed/unknown RED cannot retire the active source.
                        if (primaryMedia == null || primaryMedia.GetPayloadLength() == 0) return;
                        uint previousSsrc = _fecReceiveSsrc.Value;
                        ResetFecReceiveState();
                        receiver = _fecReceiveBuffer;
                        if (RemoteTrack != null)
                        {
                            RemoteTrack.Ssrc = wirePacket.Header.SyncSource;
                            RemoteTrack.LastRemoteSeqNum = wirePacket.Header.SequenceNumber;
                        }
                        RtcpSession?.RemoveReceptionReport(previousSsrc);
                        RtcpSession?.RecordRtpPacketReceived(wirePacket);
                        logger.LogInformation("Video receive SSRC changed from {PreviousSsrc} to {NewSsrc}; reset FEC receive state.",
                            previousSsrc, wirePacket.Header.SyncSource);
                    }

                    if (primaryMedia != null)
                    {
                        if (decoder == null)
                        {
                            media.Add(primaryMedia);
                        }
                        else
                        {
                            if (decoder.TryAddReceivedMedia(primaryMedia, out var recovered)) media.Add(primaryMedia);
                            AddRecoveredMedia(media, recovered, ref recoveredMedia);
                        }
                    }
                    foreach (var repair in repairs)
                    {
                        // Repairs are only taken with a decoder to use them.
                        if (decoder == null || !RtpUlpfecDecoder.TryParseFecPayload(repair.GetPayloadBytes(), out var info)) continue;
                        // A piggybacked repair may cover its primary media at the same wire
                        // sequence. A repair-only packet cannot protect itself or future media.
                        if (info.ProtectedSequenceNumbers.Any(sequence =>
                            unchecked((short)(sequence - wirePacket.Header.SequenceNumber)) > 0 ||
                            (sequence == wirePacket.Header.SequenceNumber && primaryMedia == null))) continue;
                        if (!decoder.TryAddReceivedFec(repair, out var recovered)) continue;
                        protectedSequences.AddRange(info.ProtectedSequenceNumbers);
                        AddRecoveredMedia(media, recovered, ref recoveredMedia);
                    }
                    // Malformed repair-only packets cannot establish sequence positions or startup coverage.
                    if (repairOnly && protectedSequences.Count == 0) return;
                    if (primaryMedia == null && protectedSequences.Count == 0)
                    {
                        // Without ULPFEC, a RED packet with no media in it holds its place in the active source's sequence.
                        if (decoder != null || sourceChanged || !_fecReceiveSsrc.HasValue) return;
                        repairOnly = true;
                    }
                    else
                    {
                        _fecReceiveSsrc = wirePacket.Header.SyncSource;
                        _fecRemoteEndPoint = remoteEndPoint;
                    }
                }
            }

            if (recoveredMedia != null)
            {
                // A packet ULPFEC recovered needn't be asked for again.
                foreach (var recovered in recoveredMedia)
                {
                    RecordPacketForLossFeedback(recovered.Header);
                }
            }

            // The coordinator serializes timer/transport delivery and invokes consumers outside its state lock.
            receiver.AddBatch(media, wirePacket.Header.SequenceNumber, repairOnly, protectedSequences);
        }

        private void AddRecoveredMedia(List<RTPPacket> media, List<RTPPacket> recovered, ref List<RTPPacket> recoveredMedia)
        {
            foreach (var packet in recovered)
            {
                FecMetrics.RecordPacketRecovered();
                media.Add(packet);
                (recoveredMedia ??= new List<RTPPacket>()).Add(packet);
            }
        }

        private static RTPPacket CreateRedBlockPacket(RTPHeader header, RtpRedBlock block)
        {
            var packet = new RTPPacket(new ArraySegment<byte>(block.Data), 0) { Header = CloneRtpHeader(header) };
            packet.Header.PayloadType = block.PayloadType;
            return packet;
        }

        internal static RTPHeader CloneRtpHeader(RTPHeader source)
        {
            return new RTPHeader
            {
                Version = source.Version,
                PaddingFlag = source.PaddingFlag,
                HeaderExtensionFlag = source.HeaderExtensionFlag,
                CSRCCount = source.CSRCCount,
                MarkerBit = source.MarkerBit,
                PayloadType = source.PayloadType,
                SequenceNumber = source.SequenceNumber,
                Timestamp = source.Timestamp,
                SyncSource = source.SyncSource,
                CSRCList = source.CSRCList == null ? null : (int[])source.CSRCList.Clone(),
                ExtensionProfile = source.ExtensionProfile,
                ExtensionLength = source.ExtensionLength,
                ExtensionPayload = source.ExtensionPayload == null ? null : (byte[])source.ExtensionPayload.Clone(),
                PayloadSize = source.PayloadSize,
                PaddingCount = source.PaddingCount,
                ReceivedTime = source.ReceivedTime
            };
        }

        private void DispatchReceivedMediaPacket(IPEndPoint remoteEndPoint, RTPPacket packet, SDPAudioVideoMediaFormat format)
        {
            if (UseBuffer())
            {
                var reorderBuffer = GetBuffer();
                reorderBuffer.Add(packet);
                while (reorderBuffer.Get(out var bufferedPacket))
                {
                    if (RemoteTrack != null)
                    {
                        LogIfWrongSeqNumber(bufferedPacket.Header, RemoteTrack);
                        RemoteTrack.LastRemoteSeqNum = bufferedPacket.Header.SequenceNumber;
                    }
                    ProcessRtpPacket(remoteEndPoint, bufferedPacket, format);
                }
            }
            else
            {
                if (RemoteTrack != null)
                {
                    RemoteTrack.LastRemoteSeqNum = packet.Header.SequenceNumber;
                }
                ProcessRtpPacket(remoteEndPoint, packet, format);
            }

            NoteDeliveredMedia(packet, format);
        }

        /// <summary>
        /// Do any additional processing for the RTP packet. For vidoe streams this method will be overridden to handle video packetisation.
        /// Audio and other media types typially don't use framing but have other processing they'd like to do.
        /// </summary>
        /// <param name="remoteEndPoint">The remote peer the RTP pakcet was received from.</param>
        /// <param name="rtpPacket">The RTP apcet received.</param>
        /// <param name="format">The SDP format for the payload ID in the RTP header.</param>
        protected virtual void ProcessRtpPacket(IPEndPoint remoteEndPoint, RTPPacket rtpPacket, SDPAudioVideoMediaFormat format)
        {
            // If not overridden the default behaviour is to raise an event to inform the owner of the RTP transport
            // that a new RTP packet has been received.
            RaiseOnRtpPacketReceivedByIndex(remoteEndPoint, rtpPacket);
        }

        public void RaiseOnReceiveReportByIndex(IPEndPoint ipEndPoint, RTCPCompoundPacket rtcpPCompoundPacket)
        {
            OnReceiveReportByIndex?.Invoke(Index, ipEndPoint, MediaType, rtcpPCompoundPacket);
        }

        protected void RaiseOnRtpEventByIndex(IPEndPoint ipEndPoint, RTPEvent rtpEvent, RTPHeader rtpHeader)
        {
            OnRtpEventByIndex?.Invoke(Index, ipEndPoint, rtpEvent, rtpHeader);
        }

        protected void RaiseOnRtpPacketReceivedByIndex(IPEndPoint ipEndPoint, RTPPacket rtpPacket)
        {
            OnRtpPacketReceivedByIndex?.Invoke(Index, ipEndPoint, MediaType, rtpPacket);
        }

        private void RaiseOnTimeoutByIndex(SDPMediaTypesEnum mediaType)
        {
            OnTimeoutByIndex?.Invoke(Index, mediaType);
        }

        // Submit all previous cached packages to self
        protected virtual void DispatchPendingPackages()
        {
            PendingPackages[] pendingPackagesArray = null;

            var isContextValid = SecureContext != null && !IsClosed;

            lock (_pendingPackagesLock)
            {
                if (isContextValid)
                {
                    pendingPackagesArray = _pendingPackagesBuffer.ToArray();
                }
                _pendingPackagesBuffer.Clear();
            }
            if (isContextValid)
            {
                foreach (var pendingPackage in pendingPackagesArray)
                {
                    if (pendingPackage != null)
                    {
                        OnReceiveRTPPacket(pendingPackage.hdr, pendingPackage.localPort, pendingPackage.remoteEndPoint, pendingPackage.buffer);
                    }
                }
            }
        }

        // Clear previous buffer
        protected virtual void ClearPendingPackages()
        {
            lock (_pendingPackagesLock)
            {
                _pendingPackagesBuffer.Clear();
            }
        }

        // Cache pending packages to use it later to prevent missing frames
        // when DTLS was not completed yet as a Server but already completed as a client
        protected virtual bool AddPendingPackage(RTPHeader hdr, int localPort, IPEndPoint remoteEndPoint, byte[] buffer)
        {
            const int MAX_PENDING_PACKAGES_BUFFER_SIZE = 32;

            if (SecureContext == null && !IsClosed)
            {
                lock (_pendingPackagesLock)
                {
                    //ensure buffer max size
                    while (_pendingPackagesBuffer.Count > 0 && _pendingPackagesBuffer.Count >= MAX_PENDING_PACKAGES_BUFFER_SIZE)
                    {
                        _pendingPackagesBuffer.RemoveAt(0);
                    }
                    _pendingPackagesBuffer.Add(new PendingPackages(hdr, localPort, remoteEndPoint, buffer));
                }
                return true;
            }
            return false;
        }

        private void LogIfWrongSeqNumber(RTPHeader header, MediaStreamTrack track)
        {
            // Checked here too so the name isn't formatted for every packet.
            if (logger.IsEnabled(LogLevel.Trace))
            {
                LogIfWrongSeqNumber(MediaType.ToString(), header, track);
            }
        }

        protected void LogIfWrongSeqNumber(string trackType, RTPHeader header, MediaStreamTrack track)
        {
            if (logger.IsEnabled(LogLevel.Trace))
            {
                if (track.LastRemoteSeqNum != 0 &&
                    header.SequenceNumber != (track.LastRemoteSeqNum + 1) &&
                    !(header.SequenceNumber == 0 && track.LastRemoteSeqNum == ushort.MaxValue))
                {
                    logger.LogTrace("{TrackType} stream sequence number jumped from {LastRemoteSeqNum} to {SequenceNumber}.", trackType, track.LastRemoteSeqNum, header.SequenceNumber);
                }
            }
        }

        /// <summary>
        /// Adjusts the expected remote end point for a particular media type.
        /// </summary>
        /// <param name="ssrc">The SSRC from the RTP packet header.</param>
        /// <param name="receivedOnEndPoint">The actual remote end point that the RTP packet came from.</param>
        /// <returns>True if remote end point for this media type was the expected one or it was adjusted. False if
        /// the remote end point was deemed to be invalid for this media type.</returns>
        protected bool AdjustRemoteEndPoint(uint ssrc, IPEndPoint receivedOnEndPoint)
        {
            bool isValidSource = false;
            IPEndPoint expectedEndPoint = DestinationEndPoint;

            if (expectedEndPoint.Address.Equals(receivedOnEndPoint.Address) && expectedEndPoint.Port == receivedOnEndPoint.Port)
            {
                // Exact match on actual and expected destination.
                isValidSource = true;
            }
            else if (AcceptRtpFromAny || (expectedEndPoint.Address.IsPrivate() && !receivedOnEndPoint.Address.IsPrivate())
                //|| (IPAddress.Loopback.Equals(receivedOnEndPoint.Address) || IPAddress.IPv6Loopback.Equals(receivedOnEndPoint.Address
                )
            {
                // The end point doesn't match BUT we were supplied a private address in the SDP and the remote source is a public address
                // so high probability there's a NAT on the network path. Switch to the remote end point (note this can only happen once
                // and only if the SSRV is 0, i.e. this is the first RTP packet.
                // If the remote end point is a loopback address then it's likely that this is a test/development 
                // scenario and the source can be trusted.
                // AC 12 Jul 2020: Commented out the expression that allows the end point to be change just because it's a loopback address.
                // A breaking case is doing an attended transfer test where two different agents are using loopback addresses. 
                // The expression allows an older session to override the destination set by a newer remote SDP.
                // AC 18 Aug 2020: Despite the carefully crafted rules below and https://github.com/sipsorcery/sipsorcery/issues/197
                // there are still cases that were a problem in one scenario but acceptable in another. To accommodate a new property
                // was added to allow the application to decide whether the RTP end point switches should be liberal or not.
                logger.LogDebug("{MediaType} end point switched for RTP ssrc {Ssrc} from {ExpectedEndPoint} to {ReceivedOnEndPoint}.", MediaType, ssrc, expectedEndPoint, receivedOnEndPoint);

                DestinationEndPoint = receivedOnEndPoint;
                ControlDestinationEndPoint = GetControlEndPoint(DestinationEndPoint);

                try
                {
                    OnRtpEndPointSwitchedByIndex?.Invoke(Index, MediaType, expectedEndPoint, receivedOnEndPoint);
                }
                catch (Exception excp)
                {
                    logger.LogWarning(excp, "Exception in an OnRtpEndPointSwitchedByIndex handler. {ErrorMessage}", excp.Message);
                }

                isValidSource = true;
            }
            else if (rtpChannel?.IsAuthenticatedRemoteEndPoint(receivedOnEndPoint) == true)
            {
                // ICE has authenticated the source as one of the remote peer's addresses. Media is to be
                // received on any of them, not only the nominated pair's (RFC 8445 Section 12.2): Chrome
                // on a host with several network adapters sends from another. Where this end sends is
                // still ICE's choice (RTCPeerConnection follows its nominated pair), so no switch.
                logger.LogDebug("{MediaType} RTP for ssrc {Ssrc} accepted from ICE authenticated end point {ReceivedOnEndPoint}, still sending to {ExpectedEndPoint}.", MediaType, ssrc, receivedOnEndPoint, expectedEndPoint);
                isValidSource = true;
            }
            else
            {
                logger.LogWarning("RTP packet with SSRC {Ssrc} received from unrecognised end point {ReceivedOnEndPoint}.", ssrc, receivedOnEndPoint);
            }

            return isValidSource;
        }

        /// <summary>
        /// Creates a new RTCP session for a media track belonging to this RTP session. The
        /// reporting session gets a CNAME of its own, which means the stream cannot be
        /// synchronised against any other stream. Prefer the overload that takes the owning RTP
        /// session's CNAME.
        /// </summary>
        /// <returns>A new RTCPSession object. The RTCPSession must have its Start method called
        /// in order to commence sending RTCP reports.</returns>
        public bool CreateRtcpSession()
        {
            return CreateRtcpSession(null);
        }

        /// <summary>
        /// Creates a new RTCP session for a media track belonging to this RTP session.
        /// </summary>
        /// <param name="cname">The CNAME for the RTP session this stream belongs to. All the
        /// streams of one RTP session must share a CNAME for the remote party to be able to
        /// synchronise them against each other. If null a CNAME unique to this stream is
        /// generated.</param>
        /// <returns>A new RTCPSession object. The RTCPSession must have its Start method called
        /// in order to commence sending RTCP reports.</returns>
        public bool CreateRtcpSession(string cname)
        {
            return CreateRtcpSession(cname, null);
        }

        /// <summary>
        /// Creates a new RTCP session for a media track belonging to this RTP session.
        /// </summary>
        /// <param name="cname">The CNAME for the RTP session this stream belongs to, see <see cref="CreateRtcpSession(string)"/>.</param>
        /// <param name="clock">The RTP session's clock, which all its streams stamp their sender reports from. If
        /// null the stream gets a clock of its own.</param>
        /// <returns>True if a new RTCP session was created, false if the stream already had one.</returns>
        internal bool CreateRtcpSession(string cname, NtpClock clock)
        {
            if (RtcpSession == null)
            {
                RtcpSession = new RTCPSession(MediaType, 0, cname, clock);
                RtcpSession.OnTimeout += RaiseOnTimeoutByIndex;

                return true;
            }
            return false;
        }

        /// <summary>
        /// Sets the RTP clock rate on this stream's reporting session from the negotiated media
        /// format. The reporting session needs it to put an RTP timestamp in its sender reports
        /// that corresponds to the report's NTP timestamp, and to measure interarrival jitter in
        /// RTP timestamp units as RFC3550 section 6.4.1 requires.
        /// </summary>
        /// <param name="capabilities">The negotiated formats for this stream, highest priority first.
        /// The sending rate is taken from the first format that is a media codec rather than a
        /// telephone event, which carries its own clock rate but is not the stream's media clock.
        /// The receiving rate of every media codec is set per payload type, since the remote
        /// party is free to send a different one of them.</param>
        internal void SetRtcpRtpClockRate(List<SDPAudioVideoMediaFormat> capabilities)
        {
            if (RtcpSession == null || capabilities == null)
            {
                return;
            }

            // The remote party can send any of the negotiated formats, not just the first one,
            // so the reporting session gets the clock rate of each of them to measure the
            // jitter of received packets in their own RTP timestamp units. These always come from
            // the negotiation: the rate of a payload type is fixed by its rtpmap.
            var receiveClockRates = new Dictionary<int, int>();
            int firstClockRate = 0;

            foreach (var format in capabilities)
            {
                if (format.IsEmpty() ||
                    string.Equals(format.Name(), SDP.TELEPHONE_EVENT_ATTRIBUTE, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var clockRate = format.RtpClockRate();

                    if (clockRate > 0)
                    {
                        receiveClockRates[format.ID] = clockRate;

                        if (firstClockRate == 0)
                        {
                            firstClockRate = clockRate;
                        }
                    }
                }
                catch (ApplicationException excp)
                {
                    // A malformed rtpmap makes the AudioFormat, VideoFormat and TextFormat
                    // constructors throw this. It should not stop the stream being set up; if no
                    // rate can be determined the reporting session falls back to not extrapolating.
                    logger.LogWarning(excp, "Could not determine the RTP clock rate for {MediaType} format {Format}. {ErrorMessage}", MediaType, format.ID, excp.Message);
                }
            }

            RtcpSession.SetReceivePayloadClockRates(receiveClockRates);

            // Leave a sending rate that has already been set alone, it may have been set by the application.
            if (RtcpSession.PayloadSampleRateHz == 0 && firstClockRate > 0)
            {
                RtcpSession.PayloadSampleRateHz = firstClockRate;
            }
        }

        /// <summary>
        /// Sets the remote end points for a media type supported by this RTP session.
        /// </summary>
        /// <param name="rtpEndPoint">The remote end point for RTP packets corresponding to the media type.</param>
        /// <param name="rtcpEndPoint">The remote end point for RTCP packets corresponding to the media type.</param>
        public void SetDestination(IPEndPoint rtpEndPoint, IPEndPoint rtcpEndPoint)
        {
            DestinationEndPoint = rtpEndPoint;
            ControlDestinationEndPoint = rtcpEndPoint;
        }

        /// <summary>
        /// Has the next send pick its format again, from what the latest offer/answer exchange
        /// agreed (RFC 3264 section 7). Each stream type keeps the format it picks on its first send.
        /// </summary>
        internal virtual void ResetSendingFormat()
        { }

        /// <summary>
        /// Raises the stream type's formats negotiated event with what the last exchange agreed, if there's
        /// anything to report.
        /// </summary>
        internal virtual void CheckFormatsNegotiation()
        { }

        /// <summary>
        /// The formats the last exchange agreed, for the formats-negotiated events: the local track's, in its order
        /// and with its payload types, each with the fmtp the remote party gave it. That's what the far end asked
        /// for, which an application sets its encoder from. Where a codec's fmtp is each side's own (Opus, say) the
        /// local track's <see cref="MediaStreamTrack.Capabilities"/> have ours, and the remote track's theirs.
        /// </summary>
        internal List<SDPAudioVideoMediaFormat> GetAgreedFormatsWithTheirFmtp()
        {
            var ours = LocalTrack?.Capabilities;
            var theirs = RemoteTrack?.Capabilities;

            if (ours == null || theirs == null || theirs.Count == 0)
            {
                return ours;
            }

            var result = new List<SDPAudioVideoMediaFormat>(ours.Count);
            foreach (var format in ours)
            {
                var withTheirs = format;

                // A loop, not FirstOrDefault: the struct's default isn't Empty.
                foreach (var their in theirs)
                {
                    if (their.ID == format.ID && SDPAudioVideoMediaFormat.AreMatch(their, format))
                    {
                        if (!string.Equals(their.Fmtp, format.Fmtp, StringComparison.Ordinal))
                        {
                            withTheirs = format.WithUpdatedFmtp(their.Fmtp);
                        }

                        break;
                    }
                }

                result.Add(withTheirs);
            }

            return result;
        }

        /// <summary>
        /// Attempts to get the highest priority sending format for the remote call party.
        /// </summary>
        /// <returns>The first compatible media format found for the specified media type.</returns>
        public SDPAudioVideoMediaFormat GetSendingFormat()
        {
            if (LocalTrack == null && RemoteTrack == null)
            {
                throw new ApplicationException($"Cannot get the {MediaType} sending format, missing either local or remote {MediaType} track.");
            }

            if (!TryGetSendingFormat(out var format))
            {
                throw new ApplicationException($"No compatible sending format could be found for media {MediaType}.");
            }
            return format;
        }

        /// <summary>
        /// The format <see cref="GetSendingFormat"/> gives, without throwing: false if the stream has no track or
        /// no format in common. Changes nothing.
        /// </summary>
        internal bool TryGetSendingFormat(out SDPAudioVideoMediaFormat format)
        {
            var localTrack = LocalTrack;
            var remoteTrack = RemoteTrack;
            format = SDPAudioVideoMediaFormat.Empty;

            if (localTrack == null && remoteTrack == null)
            {
                return false;
            }

            IEnumerable<SDPAudioVideoMediaFormat> formats = localTrack == null
                ? remoteTrack.Capabilities
                : remoteTrack == null
                    ? localTrack.Capabilities
                    : SDPAudioVideoMediaFormat.GetCompatibleFormats(remoteTrack.Capabilities, localTrack.Capabilities);

            if (MediaType == SDPMediaTypesEnum.video)
            {
                formats = formats?.Where(x => x.IsVideoMediaCodec);
            }
            else if (MediaType == SDPMediaTypesEnum.audio && localTrack != null && remoteTrack != null)
            {
                formats = formats?.Where(x => x.ID != NegotiatedRtpEventPayloadID);
            }

            format = formats == null
                ? SDPAudioVideoMediaFormat.Empty
                : formats.DefaultIfEmpty(SDPAudioVideoMediaFormat.Empty).First();
            return !format.IsEmpty();
        }

        /// <summary>
        /// Gets the time on the remote party's clock that an RTP timestamp it sent on this stream stands for, from the
        /// last RTCP sender report it sent for the stream (RFC 3550 section 6.4.1). The remote party stamps all its
        /// streams with the same CNAME from one clock, so to play its audio and video in sync, play together what it
        /// sent for the same time.
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp of a packet or frame received on this stream, such as the one
        /// <see cref="RTPSession.OnVideoFrameReceived"/> gives, or
        /// <see cref="SIPSorceryMedia.Abstractions.EncodedAudioFrame.RtpTimestamp"/>.</param>
        /// <returns>The remote party's time for the timestamp, in UTC, or null until the source this stream is
        /// receiving has sent a sender report. It is on the remote party's clock, which needn't agree with ours, and
        /// is only as good as the remote party's sender reports.</returns>
        public DateTime? GetRemoteWallclockTime(uint rtpTimestamp)
        {
            var rtcpSession = RtcpSession;

            if (rtcpSession != null && rtcpSession.TryGetRemoteNtpTimestamp(rtpTimestamp, out var ntpTimestamp))
            {
                return Ntp64Timestamp.GetDatetime(ntpTimestamp);
            }

            return null;
        }

        public void ProcessHeaderExtensions(RTPHeader header, IPEndPoint remoteEndPoint)
        {
            if (header.ExtensionPayload == null)
            {
                return;
            }

            foreach (var rtpHeaderExtensionData in header.GetHeaderExtensions())
            {
                if (RemoteTrack?.HeaderExtensions?.TryGetValue(rtpHeaderExtensionData.Id, out RTPHeaderExtension rtpHeaderExtension) == true)
                {
                    var value = rtpHeaderExtension.Unmarshal(header, rtpHeaderExtensionData.Data);

                    // An element that can't be read, such as one of the wrong length, has no value to raise.
                    if (value != null)
                    {
                        if (rtpHeaderExtension is AbsCaptureTimeExtension && value is TimestampPair captureTime &&
                            RemoteTrack is { } remoteTrack)
                        {
                            remoteTrack.LastAbsoluteCaptureTimestamp = captureTime;
                        }

                        OnRtpHeaderReceivedByIndex?.Invoke(Index, remoteEndPoint, MediaType, rtpHeaderExtension.Uri, value);
                    }
                }
            }
        }

        /// <summary>
        /// Gets the RTP port to use in the SDP offer or answer.
        /// </summary>
        public int GetRtpPortForSessionDescription()
        {
            if (IsUsingRelayEndPoint)
            {
                return RtpRelayEndPoint.RemotePeerRelayEndPoint.Port;
            }

            return rtpChannel switch
            {
                null => 0,
                _ when rtpChannel.RTPSrflxEndPoint != null => rtpChannel.RTPSrflxEndPoint.Port,
                _ => rtpChannel.RTPPort
            };
        }
    }
}
