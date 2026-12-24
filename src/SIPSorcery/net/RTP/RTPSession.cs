//-----------------------------------------------------------------------------
// Filename: RTPSession.cs
//
// Description: Represents an RTP session constituted of a single media stream. The session
// does not control the sockets as they may be shared by multiple sessions.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 25 Aug 2019	Aaron Clauson	    Created, Montreux, Switzerland.
// 12 Nov 2019  Aaron Clauson       Added send event method.
// 07 Dec 2019  Aaron Clauson       Big refactor. Brought in a lot of functions previously
//                                  in the RTPChannel class.
// 26 Jul 2021  Kurt Kießling       Added secure media negotiation.
// 05 Apr 2022  Christophe Irles    Simplify file using MediaSteam, AudioStream and Video Stream
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    public delegate int ProtectRtpPacket(byte[] payload, int length, out int outputBufferLength);

    /// <summary>
    /// The RTPSession class is the primary point for interacting with the Real-Time
    /// Protocol. It manages all the resources required for setting up and then sending
    /// and receiving RTP packets. This class IS designed to be inherited by child 
    /// classes and for child classes to add audio and video processing logic.
    /// </summary>
    /// <remarks>
    /// The setting up of an RTP stream involved the exchange of Session Descriptions 
    /// (SDP) with the remote party. This class has adopted the mechanism used by WebRTC.
    /// The steps are:
    /// 1. If acting as the initiator:
    ///   a. Create offer,
    ///   b. Send offer to remote party and get their answer (external to this class, requires signalling),
    ///   c. Set remote description,
    ///   d. Optionally perform any additional set up, such as negotiating SRTP keying material,
    ///   e. Call Start to commence RTCP reporting.
    /// 2. If acting as the recipient:
    ///   a. Receive offer,
    ///   b. Set remote description. This step MUST be done before an SDP answer can be generated.
    ///      This step can also result in an error condition if the codecs/formats offered aren't supported,
    ///   c. Create answer,
    ///   d. Send answer to remote party (external to this class, requires signalling),
    ///   e. Optionally perform any additional set up, such as negotiating SRTP keying material,
    ///   f. Call Start to commence RTCP reporting.
    /// </remarks>
    public class RTPSession : IMediaSession, IDisposable
    {
        /// <summary>
        /// Reduced to be smaller than MTU (1400) because header will add extra 2 bytes that will fail to deliver to linux
        /// as the real size of the package will be 1402.
        /// </summary>
        protected internal const int RTP_MAX_PAYLOAD = 1200;

        /// <summary>
        /// From libsrtp: SRTP_MAX_TRAILER_LEN is the maximum length of the SRTP trailer
        /// (authentication tag and MKI) supported by libSRTP.This value is
        /// the maximum number of octets that will be added to an RTP packet by
        /// srtp_protect().
        /// 
        /// srtp_protect():
        /// @warning This function assumes that it can write SRTP_MAX_TRAILER_LEN
        /// into the location in memory immediately following the RTP packet.
        /// Callers MUST ensure that this much writeable memory is available in
        /// the buffer that holds the RTP packet.
        /// 
        /// srtp_protect_rtcp():
        /// @warning This function assumes that it can write SRTP_MAX_TRAILER_LEN+4
        /// to the location in memory immediately following the RTCP packet.
        /// Callers MUST ensure that this much writeable memory is available in
        /// the buffer that holds the RTCP packet.
        /// </summary>
        public const int SRTP_MAX_PREFIX_LENGTH = 148;
        protected internal const int DEFAULT_AUDIO_CLOCK_RATE = 8000;
        public const int RTP_EVENT_DEFAULT_SAMPLE_PERIOD_MS = 50; // Default sample period for an RTP event as specified by RFC2833.
        public const SDPMediaTypesEnum DEFAULT_MEDIA_TYPE = SDPMediaTypesEnum.audio; // If we can't match an RTP payload ID assume it's audio.
        public const int DEFAULT_DTMF_EVENT_PAYLOAD_ID = 101;
        public const string RTP_MEDIA_PROFILE = "RTP/AVP";
        public const string RTP_SECUREMEDIA_PROFILE = "RTP/SAVP";
        protected const int SDP_SESSIONID_LENGTH = 10;             // The length of the pseudo-random string to use for the session ID.
        public const int DTMF_EVENT_DURATION = 1200;            // Default duration for a DTMF event.

        /// <summary>
        /// When there are no RTP packets being sent for an audio or video stream webrtc.lib
        /// still sends RTCP Receiver Reports with this hard coded SSRC. No doubt it's defined
        /// in an RFC somewhere but I wasn't able to find it from a quick search.
        /// </summary>
        public const uint RTCP_RR_NOSTREAM_SSRC = 4195875351U;

        /// <summary>
        /// The maximum number of RTP/RTCP packets that will be held while waiting for the
        /// secure (SRTP) context to become ready. A remote peer starts sending as soon as
        /// its own DTLS handshake completes which can precede this end finishing its SRTP
        /// set up. Rather than dropping those packets, which for a receiver are very often
        /// part of the opening key frame, they are buffered and replayed once the context
        /// is up. The bound stops a peer that never completes DTLS from growing the queue.
        /// </summary>
        public const int PENDING_SECURE_PACKETS_MAX_COUNT = 64;

        /// <summary>
        /// The maximum age of a packet held waiting for the secure context. Anything older
        /// is discarded when a new packet is buffered. Combined with
        /// <seealso cref="PENDING_SECURE_PACKETS_MAX_COUNT"/> this bounds the queue on both
        /// count and age.
        /// </summary>
        public const int PENDING_SECURE_PACKETS_MAX_AGE_MS = 5000;

        protected static readonly ILogger logger = LogFactory.CreateLogger<RTPSession>();

        protected RtpSessionConfig rtpSessionConfig;

        private bool m_acceptRtpFromAny = false;
        private string m_sdpSessionID = null;           // Need to maintain the same SDP session ID for all offers and answers.
        private ulong m_sdpAnnouncementVersion = 0;     // The SDP version needs to increase whenever the local SDP is modified (see https://tools.ietf.org/html/rfc6337#section-5.2.5).
        private string m_lastSdpContent = null;         // The last SDP generated, with a zero version, to tell whether the next one has changed.
        private readonly object m_sdpVersionLock = new object();
        internal int m_rtpChannelsCount = 0;            // Need to know the number of RTP Channels
        private int m_nextMediaInsertionOrder = 0;      // Need to keep track of insertion order of different media for SDP renegotiation.
        private readonly RtpFecPayloadTypes _fecPayloadTypes = new RtpFecPayloadTypes();

        // The stream used for the underlying RTP session to create a single RTP channel that will
        // be used to multiplex all required media streams. (see addSingleTrack())
        protected MediaStream m_primaryStream;

        protected RTPChannel MultiplexRtpChannel = null;

        protected List<List<SDPSsrcAttribute>> audioRemoteSDPSsrcAttributes = new List<List<SDPSsrcAttribute>>();
        protected List<List<SDPSsrcAttribute>> videoRemoteSDPSsrcAttributes = new List<List<SDPSsrcAttribute>>();
        protected List<List<SDPSsrcAttribute>> textRemoteSDPSsrcAttributes = new List<List<SDPSsrcAttribute>>();

        /// <summary>
        /// RTP/RTCP packets that arrived before the secure context was ready. Drained, in
        /// arrival order, as soon as the context becomes available.
        /// </summary>
        private readonly Queue<PendingSecurePacket> m_pendingSecurePackets = new Queue<PendingSecurePacket>();
        private readonly object m_pendingSecurePacketsLock = new object();

        /// <summary>
        /// Set whenever <seealso cref="m_pendingSecurePackets"/> is non-empty or being delivered. Lets
        /// the receive path skip taking the lock in the overwhelmingly common case of nothing being held.
        /// </summary>
        private volatile bool m_hasPendingSecurePackets = false;

        /// <summary>
        /// Set while one thread delivers the held packets (guarded by <seealso cref="m_pendingSecurePacketsLock"/>).
        /// Packets received meanwhile, on any socket's thread, join the queue behind them instead of being
        /// delivered alongside, so each stream gets its packets in arrival order and from one thread at a
        /// time: its depacketiser isn't thread safe.
        /// </summary>
        private bool m_drainingPendingSecurePackets = false;

        /// <summary>
        /// An RTP or RTCP packet that arrived before the secure context was ready.
        /// </summary>
        private struct PendingSecurePacket
        {
            public int LocalPort;
            public IPEndPoint RemoteEndPoint;
            public byte[] Buffer;
            public DateTime ReceivedAt;

            /// <summary>
            /// When it was received on <see cref="TransportWideCC.Now"/>, the clock its transport-wide
            /// congestion control feedback is timed by.
            /// </summary>
            public TimeSpan Arrival;
        }

        /// <summary>
        /// Whether the session's media has changed since a remote description was last set, so it needs
        /// an offer/answer exchange: the W3C WebRTC API's negotiation-needed flag. It's set when a track is
        /// added or removed, and cleared when <see cref="SetRemoteDescription(SdpType, SDP)"/> succeeds. A
        /// new session is therefore true as soon as its first track is added: nothing has been negotiated
        /// yet. Creating an offer or answer doesn't change it, and nothing here reads it to decide which to
        /// make: <see cref="CreateOffer(IPAddress)"/> makes an offer and <see cref="CreateAnswer(IPAddress)"/>
        /// an answer. A WebRTC peer connection raises <c>onnegotiationneeded</c> from it.
        /// </summary>
        public virtual bool RequireRenegotiation { get; protected internal set; }

        /// <summary>
        /// The primary stream for this session - can be an AudioStream or a VideoStream
        /// </summary>
        public MediaStream PrimaryStream
        {
            get
            {
                return m_primaryStream;
            }
        }

        /// <summary>
        /// The primary Audio Stream for this session
        /// </summary>
        public AudioStream AudioStream
        {
            get
            {
                if (AudioStreamList.Count > 0)
                {
                    return AudioStreamList[0];
                }
                return null;
            }
        }

        /// <summary>
        /// The primary Video Stream for this session
        /// </summary>
        public VideoStream VideoStream
        {
            get
            {
                if (VideoStreamList.Count > 0)
                {
                    return VideoStreamList[0];
                }
                return null;
            }
        }

        public TextStream TextStream
        {
            get
            {
                if (TextStreamList.Count > 0)
                {
                    return TextStreamList[0];
                }
                return null;
            }
        }

        /// <summary>
        /// The primary local audio stream for this session. Will be null if we are not sending audio.
        /// </summary>
        public MediaStreamTrack AudioLocalTrack => AudioStream?.LocalTrack;

        /// <summary>
        /// The primary remote audio track for this session. Will be null if the remote party is not sending audio.
        /// </summary>
        public MediaStreamTrack AudioRemoteTrack => AudioStream?.RemoteTrack;

        /// <summary>
        /// The primary reporting session for the audio stream. Will be null if only video is being sent.
        /// </summary>
        public RTCPSession AudioRtcpSession => AudioStream?.RtcpSession;

        /// <summary>
        /// The primary Audio remote RTP end point this stream is sending media to.
        /// </summary>
        public IPEndPoint AudioDestinationEndPoint => AudioStream?.DestinationEndPoint;

        /// <summary>
        /// The primary Audio remote RTP control end point this stream is sending to RTCP reports for the media stream to.
        /// </summary>
        public IPEndPoint AudioControlDestinationEndPoint => AudioStream?.ControlDestinationEndPoint;

        /// <summary>
        /// The primary local video track for this session. Will be null if we are not sending video.
        /// </summary>
        public MediaStreamTrack VideoLocalTrack => VideoStream?.LocalTrack;

        /// <summary>
        /// The primary remote video track for this session. Will be null if the remote party is not sending video.
        /// </summary>
        public MediaStreamTrack VideoRemoteTrack => VideoStream?.RemoteTrack;

        /// <summary>
        /// The primary reporting session for the video stream. Will be null if only audio is being sent.
        /// </summary>
        public RTCPSession VideoRtcpSession => VideoStream?.RtcpSession;

        /// <summary>
        /// The primary Video remote RTP end point this stream is sending media to.
        /// </summary>
        public IPEndPoint VideoDestinationEndPoint => VideoStream?.DestinationEndPoint;

        /// <summary>
        /// The primary Video remote RTP control end point this stream is sending to RTCP reports for the media stream to.
        /// </summary>
        public IPEndPoint VideoControlDestinationEndPoint => VideoStream?.ControlDestinationEndPoint;

        /// <summary>
        /// The primary local Text track for this session. Will be null if we are not sending Text.
        /// </summary>
        public MediaStreamTrack TextLocalTrack => TextStream?.LocalTrack;

        /// <summary>
        /// The primary remote Text track for this session. Will be null if the remote party is not sending Text.
        /// </summary>
        public MediaStreamTrack TextRemoteTrack => TextStream?.RemoteTrack;

        /// <summary>
        /// The primary reporting session for the text stream. Will be null if only audio or video is being sent.
        /// </summary>
        public RTCPSession TextRtcpSession => TextStream?.RtcpSession;

        /// <summary>
        /// The primary Text remote RTP end point this stream is sending media to.
        /// </summary>
        public IPEndPoint TextDestinationEndPoint => TextStream?.DestinationEndPoint;

        /// <summary>
        /// The primary Text remote RTP control end point this stream is sending to RTCP reports for the media stream to.
        /// </summary>
        public IPEndPoint TextControlDestinationEndPoint => TextStream?.ControlDestinationEndPoint;

        /// <summary>
        /// List of all Audio Streams for this session
        /// </summary>
        public List<AudioStream> AudioStreamList { get; private set; } = new List<AudioStream>();

        /// <summary>
        /// List of all Video Streams for this session
        /// </summary>
        public List<VideoStream> VideoStreamList { get; private set; } = new List<VideoStream>();

        /// <summary>
        /// List of all Text Streams for this session
        /// </summary>
        public List<TextStream> TextStreamList { get; private set; } = new List<TextStream>();

        /// <summary>
        /// The remote party's description from the last <see cref="SetRemoteDescription(SdpType, SDP)"/> that
        /// succeeded, offer or answer, or null before one has. A description that fails doesn't replace it.
        /// </summary>
        public SDP RemoteDescription { get; protected set; }

        /// <summary>
        /// If this session is using a secure context this flag MUST be set to indicate
        /// the security delegate (SrtpProtect, SrtpUnprotect etc) have been set.
        /// </summary>
        public bool IsSecureContextReady()
        {
            if (HasAudio && !AudioStream.IsSecurityContextReady())
            {
                return false;
            }

            if (HasVideo && !VideoStream.IsSecurityContextReady())
            {
                return false;
            }

            if (HasText && !TextStream.IsSecurityContextReady())
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Whether received media has to wait for a stream's SRTP keys: any stream that must be
        /// secure (see <see cref="MediaStream.RequiresSecureContext"/>) without its keys yet.
        /// </summary>
        private bool IsAwaitingSecureContext()
        {
            if (!rtpSessionConfig.IsSecure && !rtpSessionConfig.UsesSdpCrypto)
            {
                return false;
            }

            return (HasAudio && AudioStream.IsAwaitingSecureContext) ||
                (HasVideo && VideoStream.IsAwaitingSecureContext) ||
                (HasText && TextStream.IsAwaitingSecureContext);
        }

        /// <summary>
        /// If this session is using a secure context this list MAY contain custom
        /// Crypto Suites
        /// </summary>
        public List<SDPSecurityDescription.CryptoSuites> SrtpCryptoSuites { get; set; }

        /// <summary>
        /// Indicates the maximum frame size that can be reconstructed from RTP packets during the depacketisation
        /// process.
        /// </summary>
        public int MaxReconstructedVideoFrameSize { get => VideoStream.MaxReconstructedVideoFrameSize; set => VideoStream.MaxReconstructedVideoFrameSize = value; }

        /// <summary>
        /// Indicates whether the session has been closed. Once a session is closed it cannot
        /// be restarted.
        /// </summary>
        public bool IsClosed { get; private set; }

        /// <summary>
        /// The RTCP CNAME for this session. Every stream in the session reports this same CNAME in
        /// its RTCP SDES packets and SDP ssrc attributes. RFC3550 section 6.5.1 makes the CNAME the
        /// binding between the SSRCs that belong to one sender, and a receiver needs that binding
        /// before it is allowed to synchronise the streams against each other, so a per stream
        /// CNAME would stop audio and video from being lip synced.
        /// </summary>
        public string Cname { get; private set; } = Guid.NewGuid().ToString();

        /// <summary>
        /// The wall clock all the session's streams stamp their RTCP sender reports from. Like the
        /// <see cref="Cname"/> it has to be one for the whole session for the remote party to be able
        /// to synchronise the streams against each other.
        /// </summary>
        internal NtpClock Clock { get; } = new NtpClock();

        [Obsolete("Use IsAudioStarted.")]
        public bool IsStarted => IsAudioStarted;

        /// <summary>
        /// Indicates whether the audio session has been started. Starting a audio session tells the RTP 
        /// socket to start receiving,
        /// </summary>
        public bool IsAudioStarted { get; private set; }

        /// <summary>
        /// Indicates whether the video session has been started. Starting a video session tells the RTP 
        /// socket to start receiving,
        /// </summary>
        public bool IsVideoStarted { get; private set; }

        /// <summary>
        /// Indicates whether the text session has been started. Starting a text session tells the RTP 
        /// socket to start receiving,
        /// </summary>
        public bool IsTextStarted { get; private set; }

        /// <summary>
        /// Indicates whether this session is using audio.
        /// </summary>
        public bool HasAudio
        {
            get
            {
                return AudioStream?.HasAudio == true;
            }
        }

        /// <summary>
        /// Indicates whether this session is using video.
        /// </summary>
        public bool HasVideo
        {
            get
            {
                return VideoStream?.HasVideo == true;
            }
        }

        /// <summary>
        /// Indicates whether this session is using RTT.
        /// </summary>
        public bool HasText
        {
            get
            {
                return TextStream?.HasText == true;
            }
        }

        /// <summary>
        /// If set to true RTP will be accepted from ANY remote end point. If false
        /// certain rules are used to determine whether RTP should be accepted for 
        /// a particular audio or video stream. It is recommended to leave the
        /// value to false unless a specific need exists.
        /// </summary>
        public bool AcceptRtpFromAny
        {
            get
            {
                return m_acceptRtpFromAny;
            }

            set
            {
                m_acceptRtpFromAny = value;
                foreach (var audioStream in AudioStreamList)
                {
                    audioStream.AcceptRtpFromAny = value;
                }
                foreach (var videoStream in VideoStreamList)
                {
                    videoStream.AcceptRtpFromAny = value;
                }
                foreach (var textStream in TextStreamList)
                {
                    textStream.AcceptRtpFromAny = value;
                }
            }
        }

        /// <summary>
        /// Set if the session has been bound to a specific IP address.
        /// Normally not required but some esoteric call or network set ups may need.
        /// </summary>
        public IPAddress RtpBindAddress => rtpSessionConfig.BindAddress;

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common text formats is set. (on the primary one)
        /// </summary>
        public event Action<List<TextFormat>> OnTextFormatsNegotiated;

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common text formats is set. (using its index)
        /// </summary>
        public event Action<int, List<TextFormat>> OnTextFormatsNegotiatedByIndex;

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common audio formats is set. (on the primary one)
        /// </summary>
        public event Action<List<AudioFormat>> OnAudioFormatsNegotiated;

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common audio formats is set. (using its index)
        /// </summary>
        public event Action<int, List<AudioFormat>> OnAudioFormatsNegotiatedByIndex;

        /// <summary>
        /// Event for receiving an encoded audio frame from the remote party. Encoded in this
        /// case refers to media encoding, e.g. PCMU, OPUS. For audio payloads RTP framing is not
        /// typically used so each frame will correspond to a single RTP packet. This event
        /// aggregates receiving audio frames from all media stream attached to the RTP session.
        /// The media stream index can be used to identify which stream the frame is from in
        /// the case there are multiple audio streams.
        /// </summary>
        public event Action<EncodedAudioFrame> OnAudioFrameReceived;

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common video formats is set. (on the primary one)
        /// </summary>
        public event Action<List<VideoFormat>> OnVideoFormatsNegotiated;

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common video formats is set. (using its index)
        /// </summary>
        public event Action<int, List<VideoFormat>> OnVideoFormatsNegotiatedByIndex;

        /// <summary>
        /// Gets fired when a full video frame is reconstructed from one or more RTP packets
        /// received from the remote party. (on the primary one)
        /// </summary>
        /// <remarks>
        ///  - Received from end point,
        ///  - The frame timestamp,
        ///  - The encoded video frame payload.
        ///  - The video format of the encoded frame.
        /// </remarks>
        public event Action<IPEndPoint, uint, byte[], VideoFormat> OnVideoFrameReceived;

        /// <summary>
        /// Gets fired when a full video frame is reconstructed from one or more RTP packets
        /// received from the remote party. (using its index)
        /// </summary>
        /// <remarks>
        ///  - Index of the VideoStream
        ///  - Received from end point,
        ///  - The frame timestamp,
        ///  - The encoded video frame payload.
        ///  - The video format of the encoded frame.
        /// </remarks>
        public event Action<int, IPEndPoint, uint, byte[], VideoFormat> OnVideoFrameReceivedByIndex;

        /// <summary>
        /// It's recommended to use the <see cref="OnAudioFrameReceived"/> and <see cref="OnVideoFrameReceived"/>
        /// events where applicable in preference to this was lowl level RTP packet event.
        /// 
        /// Gets fired when an RTP packet is received from a remote party. (on the primary one)
        /// Parameters are:
        ///  - Remote endpoint packet was received from,
        ///  - The media type the packet contains, will be audio or video,
        ///  - The full RTP packet.
        /// </summary>
        public event Action<IPEndPoint, SDPMediaTypesEnum, RTPPacket> OnRtpPacketReceived;

        /// <summary>
        /// It's recommended to use the <see cref="OnAudioFrameReceived"/> and <see cref="OnVideoFrameReceived"/>
        /// events where applicable in preference to this was lowl level RTP packet event.
        /// 
        /// Gets fired when an RTP packet is received from a remote party (using its index).
        /// Parameters are:
        ///  - index of the AudioStream or VideoStream
        ///  - Remote endpoint packet was received from,
        ///  - The media type the packet contains, will be audio or video,
        ///  - The full RTP packet.
        /// </summary>
        public event Action<int, IPEndPoint, SDPMediaTypesEnum, RTPPacket> OnRtpPacketReceivedByIndex;

        /// <summary>
        /// Gets fired when an RTP Header packet is received from a remote party. (on the primary one)
        /// Parameters are:
        ///  - Remote endpoint packet was received from,
        ///  - The media type the packet contains, will be audio or video,
        ///  - The RTP Header extension URI,
        ///  - Object/Value of the header
        /// </summary>
        public event Action<IPEndPoint, SDPMediaTypesEnum, string, object> OnRtpHeaderReceived;

        /// <summary>
        /// Gets fired when an RTP Header packet is received from a remote party.
        /// Parameters are:
        ///  - index of the AudioStream or VideoStream
        ///  - Remote endpoint packet was received from,
        ///  - The media type the packet contains, will be audio or video,
        ///  - The RTP Header extension URI,
        ///  - Object/Value of the header
        /// </summary>
        public event Action<int, IPEndPoint, SDPMediaTypesEnum, string, object> OnRtpHeaderReceivedByIndex;

        /// <summary>
        /// Gets fired when an RTP event is detected on the remote call party's RTP stream (on the primary one).
        /// </summary>
        public event Action<IPEndPoint, RTPEvent, RTPHeader> OnRtpEvent;

        /// <summary>
        /// Gets fired when an RTP event is detected on the remote call party's RTP stream (using its index).
        /// </summary>
        public event Action<int, IPEndPoint, RTPEvent, RTPHeader> OnRtpEventByIndex;

        /// <summary>
        /// Gets fired when the RTP session and underlying channel are closed.
        /// </summary>
        public event Action<string> OnRtpClosed;

        /// <summary>
        /// Gets fired when an RTCP BYE packet is received from the remote party.
        /// The string parameter contains the BYE reason. Normally a BYE
        /// report means the RTP session is finished. But... cases have been observed where
        /// an RTCP BYE is received when a remote party is put on hold and then the session
        /// resumes when take off hold. It's up to the application to decide what action to
        /// take when n RTCP BYE is received.
        /// </summary>
        public event Action<string> OnRtcpBye;

        /// <summary>
        /// Fires when the connection for a media type (the primary one) is classified as timed out due to not
        /// receiving any RTP or RTCP packets within the given period.
        /// </summary>
        public event Action<SDPMediaTypesEnum> OnTimeout;

        /// <summary>
        /// Fires when the connection for a media type (using its index) is classified as timed out due to not
        /// receiving any RTP or RTCP packets within the given period.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum> OnTimeoutByIndex;

        /// <summary>
        /// Fires when a stream's RTP from the remote party starts arriving from an address other than the
        /// one expected, and the stream switches to sending there (a NAT between the parties, most likely).
        /// The parameters are the stream's index, its media type, the old address and the new one. See
        /// <see cref="MediaStream.OnRtpEndPointSwitchedByIndex"/>.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum, IPEndPoint, IPEndPoint> OnRtpEndPointSwitched;

        /// <summary>
        /// Gets fired when an RTCP report is received (the primary one). This event is for diagnostics only.
        /// </summary>
        public event Action<IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> OnReceiveReport;

        /// <summary>
        /// Fires when the remote party asks for a key frame on the first stream of a media type we send: a Picture
        /// Loss Indication (RFC 4585 section 6.3.1), or a Full Intra Request (RFC 5104 section 4.3.1) with a new command
        /// sequence number. The video encoder should make its next frame a key frame, for example with
        /// <see cref="IVideoSource.ForceKeyFrame"/>. The parameter is the media type, video in practice.
        /// </summary>
        public event Action<SDPMediaTypesEnum> OnKeyFrameRequested;

        /// <summary>
        /// Fires as <see cref="OnKeyFrameRequested"/> does, for every stream. The parameters are the stream's index
        /// and media type.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum> OnKeyFrameRequestedByIndex;

        /// <summary>
        /// Gets fired when an RTCP report is received (using its index). This event is for diagnostics only.
        /// </summary>
        public event Action<int, IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> OnReceiveReportByIndex;

        /// <summary>
        /// Gets fired when an RTCP report is sent (the primary one). This event is for diagnostic purposes only.
        /// </summary>
        public event Action<SDPMediaTypesEnum, RTCPCompoundPacket> OnSendReport;

        /// <summary>
        /// Gets fired when an RTCP report is sent (using its index). This event is for diagnostic purposes only.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum, RTCPCompoundPacket> OnSendReportByIndex;

        /// <summary>
        /// Gets fired when the start method is called on the session. This is the point
        /// audio and video sources should commence generating samples.
        /// </summary>
        public event Action OnStarted;

        /// <summary>
        /// Gets fired when the session is closed. This is the point audio and video
        /// source should stop generating samples.
        /// </summary>
        public event Action OnClosed;

        /// <summary>
        /// Raised once a remote description has been applied, with the description, after the
        /// formats-negotiated events. Not raised for a description that fails, which changes nothing.
        /// For a peer connection it's raised before the description is finished with: the signalling
        /// state, the header extension IDs and the track events come after. OnDescriptionSet comes last.
        /// </summary>
        public event Action<SDP> OnRemoteDescriptionChanged;

        /// <summary>
        /// Raised once for each description set on the session, local or remote, offer, answer, provisional
        /// answer or rollback, whether it succeeded or failed, as the last thing the call does: for a peer
        /// connection, after its signalling state change and track events. The record has the SDP, the result,
        /// the negotiator's decision for each of a remote description's m-lines, and the streams before and after.
        /// </summary>
        /// <remarks>
        /// The record is built only when the event has a handler. It isn't raised for a call that throws. An
        /// exception from a handler is thrown from the call that set the description, which is set by then. A
        /// description set by a handler of an event the call raises is recorded first, as its call ends first
        /// (<see cref="SdpDescriptionRecord.Sequence"/>).
        /// </remarks>
        [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
        public event Action<SdpDescriptionRecord> OnDescriptionSet
        {
            add => _descriptionRecorder.DescriptionSet += value;
            remove => _descriptionRecorder.DescriptionSet -= value;
        }

        private readonly SdpDescriptionRecorder _descriptionRecorder = new SdpDescriptionRecorder();

        /// <summary>
        /// Creates a new RTP session. The synchronisation source and sequence number are initialised to
        /// pseudo random values.
        /// </summary>
        /// <param name="isRtcpMultiplexed">If true RTCP reports will be multiplexed with RTP on a single channel.
        /// If false (standard mode) then a separate socket is used to send and receive RTCP reports.</param>
        /// <param name="isSecure">If true indicated this session is using SRTP to encrypt and authorise
        /// RTP and RTCP packets. No communications or reporting will commence until the 
        /// is explicitly set as complete.</param>
        /// <param name="isMediaMultiplexed">If true only a single RTP socket will be used for both audio
        /// and video (standard case for WebRTC). If false two separate RTP sockets will be used for
        /// audio and video (standard case for VoIP).</param>
        /// <param name="bindAddress">Optional. If specified this address will be used as the bind address for any RTP
        /// and control sockets created. Generally this address does not need to be set. The default behaviour
        /// is to bind to [::] or 0.0.0.0,d depending on system support, which minimises network routing
        /// causing connection issues.</param>
        /// <param name="bindPort">Optional. If specified a single attempt will be made to bind the RTP socket
        /// on this port. It's recommended to leave this parameter as the default of 0 to let the Operating
        /// System select the port number.</param>
        public RTPSession(bool isMediaMultiplexed, bool isRtcpMultiplexed, bool isSecure, IPAddress bindAddress = null, int bindPort = 0, PortRange portRange = null)
            : this(new RtpSessionConfig
            {
                IsMediaMultiplexed = isMediaMultiplexed,
                IsRtcpMultiplexed = isRtcpMultiplexed,
                RtpSecureMediaOption = isSecure ? RtpSecureMediaOptionEnum.DtlsSrtp : RtpSecureMediaOptionEnum.None,
                BindAddress = bindAddress,
                BindPort = bindPort,
                RtpPortRange = portRange
            })
        {
        }

        /// <summary>
        /// Creates a new RTP session. The synchronisation source and sequence number are initialised to
        /// pseudo random values.
        /// </summary>
        /// <param name="config">Contains required settings.</param>
        public RTPSession(RtpSessionConfig config)
        {
            rtpSessionConfig = config;
            m_sdpSessionID = Crypto.GetRandomInt(SDP_SESSIONID_LENGTH).ToString();

            if (rtpSessionConfig.UsesSdpCrypto)
            {
                SrtpCryptoSuites = new List<SDPSecurityDescription.CryptoSuites>();
                SrtpCryptoSuites.Add(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80);
                SrtpCryptoSuites.Add(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32);
            }
        }

        protected void ResetRemoteSDPSsrcAttributes()
        {
            audioRemoteSDPSsrcAttributes.Clear();
            videoRemoteSDPSsrcAttributes.Clear();
            textRemoteSDPSsrcAttributes.Clear();
        }

        protected void AddRemoteSDPSsrcAttributes(SDPMediaTypesEnum mediaType, List<SDPSsrcAttribute> sdpSsrcAttributes)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                audioRemoteSDPSsrcAttributes.Add(sdpSsrcAttributes);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                videoRemoteSDPSsrcAttributes.Add(sdpSsrcAttributes);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                textRemoteSDPSsrcAttributes.Add(sdpSsrcAttributes);
            }
        }

        protected void LogRemoteSDPSsrcAttributes()
        {
            var stringBuilder = new StringBuilder("Audio:[ ");
            foreach (var audioRemoteSDPSsrcAttribute in audioRemoteSDPSsrcAttributes)
            {
                foreach (var attr in audioRemoteSDPSsrcAttribute)
                {
                    stringBuilder.Append(attr.SSRC).Append(" - ");
                }
            }
            stringBuilder.Append("] \r\n Video: [ ");
            foreach (var videoRemoteSDPSsrcAttribute in videoRemoteSDPSsrcAttributes)
            {
                stringBuilder.Append(" [");
                foreach (var attr in videoRemoteSDPSsrcAttribute)
                {
                    stringBuilder.Append(attr.SSRC).Append(" - ");
                }
                stringBuilder.Append("] ");
            }
            stringBuilder.Append("] \r\n Text: [ ");
            foreach (var textRemoteSDPSsrcAttribute in textRemoteSDPSsrcAttributes)
            {
                stringBuilder.Append(" [");
                foreach (var attr in textRemoteSDPSsrcAttribute)
                {
                    stringBuilder.Append(attr.SSRC).Append(" - ");
                }
                stringBuilder.Append("] ");
            }
            stringBuilder.Append(" ]");
            var str = stringBuilder.ToString();
            logger.LogDebug("LogRemoteSDPSsrcAttributes: {RemoteSDPSsrcAttributes}", str);
        }

        private void CreateRtcpSession(MediaStream mediaStream)
        {
            if (mediaStream.CreateRtcpSession(Cname, Clock))
            {
                mediaStream.OnTimeoutByIndex += RaiseOnTimeOut;
                mediaStream.OnRtpEndPointSwitchedByIndex += RaiseOnRtpEndPointSwitched;
                mediaStream.OnSendReportByIndex += RaiseOnSendReport;
                mediaStream.OnRtpEventByIndex += RaisedOnRtpEvent;
                mediaStream.OnRtpPacketReceivedByIndex += RaisedOnRtpPacketReceived;
                mediaStream.OnRtpHeaderReceivedByIndex += RaisedOnRtpHeaderReceived;
                mediaStream.OnReceiveReportByIndex += RaisedOnOnReceiveReport;
                mediaStream.OnKeyFrameRequestedByIndex += RaiseOnKeyFrameRequested;
                mediaStream.RtcpSession.OnReportReadyToSend += SendRtcpReport;

                if (mediaStream.MediaType == SDPMediaTypesEnum.audio)
                {
                    var audioStream = mediaStream as AudioStream;
                    if (audioStream != null)
                    {
                        audioStream.OnAudioFormatsNegotiatedByIndex += RaisedOnAudioFormatsNegotiated;
                        audioStream.GetSessionFrameHandler = () => OnAudioFrameReceived;
                    }
                }
                else if (mediaStream.MediaType == SDPMediaTypesEnum.text)
                {
                    var textStream = mediaStream as TextStream;
                    if (textStream != null)
                    {
                        textStream.OnTextFormatsNegotiatedByIndex += RaisedOnTextFormatsNegotiated;

                        // Text streams currently need to dal with the encoded media by directly
                        // handling the RTP packets with one of the OnRtpPacketReceived events.
                    }
                }
                else
                {
                    var videoStream = mediaStream as VideoStream;
                    if (videoStream != null)
                    {
                        videoStream.OnVideoFormatsNegotiatedByIndex += RaisedOnVideoFormatsNegotiated;
                        videoStream.OnVideoFrameReceivedByIndex += RaisedOnOnVideoFrameReceived;
                    }
                }
            }
        }

        private void CloseRtcpSession(MediaStream mediaStream, string reason)
        {
            if (mediaStream.RtcpSession != null)
            {
                mediaStream.OnTimeoutByIndex -= RaiseOnTimeOut;
                mediaStream.OnRtpEndPointSwitchedByIndex -= RaiseOnRtpEndPointSwitched;
                mediaStream.OnSendReportByIndex -= RaiseOnSendReport;
                mediaStream.OnRtpEventByIndex -= RaisedOnRtpEvent;
                mediaStream.OnRtpPacketReceivedByIndex -= RaisedOnRtpPacketReceived;
                mediaStream.OnReceiveReportByIndex -= RaisedOnOnReceiveReport;
                mediaStream.OnKeyFrameRequestedByIndex -= RaiseOnKeyFrameRequested;

                if (mediaStream.MediaType == SDPMediaTypesEnum.audio)
                {
                    var audioStream = mediaStream as AudioStream;
                    if (audioStream != null)
                    {
                        audioStream.OnAudioFormatsNegotiatedByIndex -= RaisedOnAudioFormatsNegotiated;
                        audioStream.GetSessionFrameHandler = null;
                    }
                }
                else if (mediaStream.MediaType == SDPMediaTypesEnum.text)
                {
                    var textStream = mediaStream as TextStream;
                    if (textStream != null)
                    {
                        textStream.OnTextFormatsNegotiatedByIndex -= RaisedOnTextFormatsNegotiated;
                    }
                }
                else
                {
                    var videoStream = mediaStream as VideoStream;
                    if (videoStream != null)
                    {
                        videoStream.OnVideoFormatsNegotiatedByIndex -= RaisedOnVideoFormatsNegotiated;
                        videoStream.OnVideoFrameReceivedByIndex -= RaisedOnOnVideoFrameReceived;
                    }
                }

                mediaStream.RtcpSession?.Close(reason);
                mediaStream.RtcpSession = null;
            }
        }

        private void RaiseOnRtpEndPointSwitched(int index, SDPMediaTypesEnum media, IPEndPoint from, IPEndPoint to)
        {
            OnRtpEndPointSwitched?.Invoke(index, media, from, to);
        }

        private void RaiseOnTimeOut(int index, SDPMediaTypesEnum media)
        {
            if (index == 0)
            {
                OnTimeout?.Invoke(media);
            }
            OnTimeoutByIndex?.Invoke(index, media);
        }

        private void RaiseOnSendReport(int index, SDPMediaTypesEnum media, RTCPCompoundPacket report)
        {
            if (index == 0)
            {
                OnSendReport?.Invoke(media, report);
            }
            OnSendReportByIndex?.Invoke(index, media, report);
        }

        private void RaisedOnRtpEvent(int index, IPEndPoint ipEndPoint, RTPEvent rtpEvent, RTPHeader rtpHeader)
        {
            if (index == 0)
            {
                OnRtpEvent?.Invoke(ipEndPoint, rtpEvent, rtpHeader);
            }
            OnRtpEventByIndex?.Invoke(index, ipEndPoint, rtpEvent, rtpHeader);
        }

        private void RaisedOnRtpPacketReceived(int index, IPEndPoint ipEndPoint, SDPMediaTypesEnum media, RTPPacket rtpPacket)
        {
            if (index == 0)
            {
                OnRtpPacketReceived?.Invoke(ipEndPoint, media, rtpPacket);
            }
            OnRtpPacketReceivedByIndex?.Invoke(index, ipEndPoint, media, rtpPacket);
        }

        private void RaisedOnRtpHeaderReceived(int index, IPEndPoint ipEndPoint, SDPMediaTypesEnum media, String uri, Object value)
        {
            if (index == 0)
            {
                OnRtpHeaderReceived?.Invoke(ipEndPoint, media, uri, value);
            }
            OnRtpHeaderReceivedByIndex?.Invoke(index, ipEndPoint, media, uri, value);
        }

        private void RaiseOnKeyFrameRequested(int index, SDPMediaTypesEnum media)
        {
            if (index == 0)
            {
                OnKeyFrameRequested?.Invoke(media);
            }
            OnKeyFrameRequestedByIndex?.Invoke(index, media);
        }

        private void RaisedOnOnReceiveReport(int index, IPEndPoint ipEndPoint, SDPMediaTypesEnum media, RTCPCompoundPacket report)
        {
            if (index == 0)
            {
                OnReceiveReport?.Invoke(ipEndPoint, media, report);
            }
            OnReceiveReportByIndex?.Invoke(index, ipEndPoint, media, report);
        }

        private void RaisedOnAudioFormatsNegotiated(int index, List<AudioFormat> audioFormats)
        {
            if (index == 0)
            {
                OnAudioFormatsNegotiated?.Invoke(audioFormats);
            }
            OnAudioFormatsNegotiatedByIndex?.Invoke(index, audioFormats);
        }

        private void RaisedOnVideoFormatsNegotiated(int index, List<VideoFormat> videoFormats)
        {
            if (index == 0)
            {
                OnVideoFormatsNegotiated?.Invoke(videoFormats);
            }
            OnVideoFormatsNegotiatedByIndex?.Invoke(index, videoFormats);
        }

        private void RaisedOnTextFormatsNegotiated(int index, List<TextFormat> textFormats)
        {
            if (index == 0)
            {
                OnTextFormatsNegotiated?.Invoke(textFormats);
            }
            OnTextFormatsNegotiatedByIndex?.Invoke(index, textFormats);
        }

        private void RaisedOnOnVideoFrameReceived(int index, IPEndPoint ipEndPoint, uint timestamp, byte[] frame, VideoFormat videoFormat)
        {
            if (index == 0)
            {
                OnVideoFrameReceived?.Invoke(ipEndPoint, timestamp, frame, videoFormat);
            }
            OnVideoFrameReceivedByIndex?.Invoke(index, ipEndPoint, timestamp, frame, videoFormat);
        }

        /// <summary>
        /// The last offer and answer created, one of which <see cref="SetLocalDescription(SdpType, SDP)"/> has to
        /// be given, with what each changes once it's set (W3C WebRTC section 4.4.2: [[LastCreatedOffer]] and
        /// [[LastCreatedAnswer]]). Both are forgotten once an answer completes an exchange.
        /// </summary>
        private protected CreatedDescription _lastCreatedOffer;
        private protected CreatedDescription _lastCreatedAnswer;

        /// <summary>
        /// Set when an offer of ours has been set since the last exchange completed, so a remote answer has an
        /// offer it answers.
        /// </summary>
        private bool _isLocalOfferSet;

        /// <summary>
        /// Set when a remote offer has been set and no offer or answer of ours since: see
        /// <see cref="IsRemoteOfferPending"/>.
        /// </summary>
        private bool _isRemoteOfferPending;

        /// <summary>
        /// Whether a remote offer is waiting for our answer, so a track added now is answered with. A WebRTC
        /// peer connection has it from its signalling state.
        /// </summary>
        private protected virtual bool IsRemoteOfferPending => _isRemoteOfferPending;

        /// <summary>
        /// An offer or answer this session created, and what it changes once it's set as the session's own.
        /// Creating one changes nothing (RFC 9429 sections 4.1.8 and 4.1.9).
        /// </summary>
        private protected sealed class CreatedDescription
        {
            /// <summary>Whether it's an offer or an answer.</summary>
            public SdpType Type;

            /// <summary>The SDP, as handed to the application.</summary>
            public string Sdp;

            /// <summary>
            /// The SDP object <see cref="CreateOffer(IPAddress)"/> or <see cref="CreateAnswer(IPAddress)"/>
            /// returned, which the application may add to before it sets and sends it.
            /// </summary>
            public SDP Description;

            /// <summary>
            /// Inactive local tracks for streams that have only a remote track, which the SDP has an m-line for.
            /// </summary>
            public readonly List<(MediaStream Stream, MediaStreamTrack Track)> NewTracks = new List<(MediaStream, MediaStreamTrack)>();

            /// <summary>
            /// The direction each local track has in the SDP, and the one it had before an answer narrowed it,
            /// where they differ from the track's when the SDP was created.
            /// </summary>
            public readonly List<TrackDirection> Directions = new List<TrackDirection>();

            /// <summary>An offer's video FEC payload types, or null for an answer.</summary>
            public RtpFecPayloadTypes.OfferDraft Fec;

            /// <summary>SDES: our keys in the SDP, per stream.</summary>
            public List<SdpLocalKeys> LocalKeys;

            /// <summary>WebRTC: the ID and URI the SDP gives each local track's header extensions.</summary>
            public List<SdpHeaderExtensionChoice> HeaderExtensions;

            /// <summary>WebRTC: the ID of each header extension URI after this SDP, for the next one.</summary>
            public Dictionary<string, int> HeaderExtensionIds;

            /// <summary>
            /// An offer: the formats codec preferences chose for each stream's m-line, or null where it has the
            /// local track's.
            /// </summary>
            public readonly List<(MediaStream Stream, List<SDPAudioVideoMediaFormat> Formats)> OfferedFormats =
                new List<(MediaStream, List<SDPAudioVideoMediaFormat>)>();

            /// <summary>
            /// An answer: the formats codec preferences set after the remote offer chose for a stream, where they
            /// differ from the ones it agreed with the preferences it had.
            /// </summary>
            public readonly List<AnswerFormats> Formats = new List<AnswerFormats>();
        }

        /// <summary>
        /// The formats an answer gives a stream, chosen by codec preferences set after the remote offer, with the
        /// local track's formats when the answer was created: the change is made only if it still has them.
        /// </summary>
        private protected sealed class AnswerFormats
        {
            public MediaStream Stream;
            public MediaStreamTrack Track;
            public List<SDPAudioVideoMediaFormat> FromFormats;

            /// <summary>The formats, as the negotiator chose them (<see cref="SdpNegotiator.ChooseAnswerFormats"/>).</summary>
            public SdpMediaNegotiation Chosen;
        }

        /// <summary>
        /// A local track's direction in a created offer or answer, and the one it had before an answer narrowed
        /// it, with the ones the track had when the SDP was created: the change is made only if it still has them,
        /// and the application hasn't set a direction since.
        /// </summary>
        private protected sealed class TrackDirection
        {
            public MediaStream Stream;
            public MediaStreamTrack Track;
            public MediaStreamStatusEnum FromStatus;
            public MediaStreamStatusEnum? FromStatusBeforeAnswer;
            public MediaStreamStatusEnum? FromApplicationStatus;
            public MediaStreamStatusEnum Status;
            public MediaStreamStatusEnum? StatusBeforeAnswer;
        }

        /// <summary>
        /// Works out an offer from the session's streams without changing any of them: the streams as the offer
        /// has them, and what the offer changes once it's set. A stream with only a remote track gets a new
        /// local track (<see cref="GetMediaStreamsForSdp"/>), a local track an earlier exchange left inactive is
        /// offered in the direction the application last set, or its default direction, and video tracks get
        /// their FEC payload types.
        /// </summary>
        /// <param name="rtpPort">The port a stream's m-line has when it's accepted (SIP), or null for none.</param>
        /// <param name="buildStreams">The streams as the offer has them.</param>
        /// <returns>The offer, without its SDP, which the caller builds from the streams.</returns>
        private protected CreatedDescription DraftOffer(Func<MediaStream, int> rtpPort, out List<SdpBuildStream> buildStreams)
        {
            var streams = GetMediaStreamsForSdp();
            var created = new CreatedDescription
            {
                Type = SdpType.offer,
                Fec = _fecPayloadTypes.DraftOffer(streams, rtpSessionConfig.IsMediaMultiplexed),
            };
            buildStreams = new List<SdpBuildStream>();

            // The payload types the offer's streams use, so a codec that codec preferences bring back doesn't take one.
            var usedPayloadIds = new HashSet<int>(streams.SelectMany(x =>
                (created.Fec.GetVideoFormats(x.Track) ?? x.Track.Capabilities ?? new List<SDPAudioVideoMediaFormat>()).Select(format => format.ID)));

            foreach (var (stream, track) in streams)
            {
                if (!ReferenceEquals(stream.LocalTrack, track))
                {
                    created.NewTracks.Add((stream, track));
                }

                var buildStream = SdpBuildStream.Take(stream, track, rtpPort?.Invoke(stream) ?? 0);
                buildStream.Formats = created.Fec.GetVideoFormats(track) ?? buildStream.Formats;

                // The codec preferences of the stream's transceiver choose and order the offer's codecs, from all
                // the track supports: a codec the last exchange left out comes back if they prefer it (RFC 9429
                // sections 5.2.1 and 5.2.2).
                List<SDPAudioVideoMediaFormat> offered = null;
                var preferences = SdpCodecPreferences.Current(stream.CodecPreferences, track.SupportedCapabilities);
                if (preferences != null && buildStream.Formats != null)
                {
                    offered = SdpCodecPreferences.Apply(SdpCodecPreferences.WithPreferredCodecs(buildStream.Formats, preferences, usedPayloadIds), preferences);
                    if (offered.Any(SdpCodecPreferences.IsChosenByPreferences))
                    {
                        buildStream.Formats = offered;
                        usedPayloadIds.UnionWith(offered.Select(x => x.ID));
                    }
                    else
                    {
                        logger.LogWarning("There's no free payload type for the {MediaType} codec preferences, so the offer has the track's formats.", stream.MediaType);
                        offered = null;
                    }
                }
                created.OfferedFormats.Add((stream, offered));

                // The offer has the application's direction: a local track an answer narrowed is offered the
                // direction it had before, and one an earlier exchange left inactive the direction the
                // application last set, or its default; one the application made inactive stays inactive. An
                // inactive track nothing narrowed (a declined stream, say) takes it when the offer is set. A
                // narrowed one keeps what it sends until the answer says (RFC 3264 section 7), so a call held
                // at the far end isn't sent to before then, nor at all if the offer fails.
                var status = track.OfferStreamStatus;
                if (status != track.StreamStatus)
                {
                    buildStream.StreamStatus = status;

                    if (track.StreamStatus == MediaStreamStatusEnum.Inactive && track.StreamStatusBeforeAnswer == null)
                    {
                        AddDirection(created, stream, track, status, null);
                    }
                }

                buildStreams.Add(buildStream);
            }

            return created;
        }

        /// <summary>
        /// Keeps a local track's direction in a created offer or answer, where it differs from the track's.
        /// </summary>
        private protected static void AddDirection(CreatedDescription created, MediaStream stream, MediaStreamTrack track,
            MediaStreamStatusEnum status, MediaStreamStatusEnum? statusBeforeAnswer)
        {
            if (status != track.StreamStatus || statusBeforeAnswer != track.StreamStatusBeforeAnswer)
            {
                created.Directions.Add(new TrackDirection
                {
                    Stream = stream,
                    Track = track,
                    FromStatus = track.StreamStatus,
                    FromStatusBeforeAnswer = track.StreamStatusBeforeAnswer,
                    FromApplicationStatus = track.ApplicationStreamStatus,
                    Status = status,
                    StatusBeforeAnswer = statusBeforeAnswer,
                });
            }
        }

        /// <summary>
        /// Makes the changes a created offer or answer keeps, once it's set as the session's own. A stream the
        /// application has since given a track, or a track whose direction it has since set, keeps the
        /// application's: the next offer has it.
        /// </summary>
        private protected virtual void ApplyCreatedDescription(CreatedDescription created)
        {
            foreach (var (stream, track) in created.NewTracks)
            {
                if (stream.LocalTrack == null)
                {
                    stream.LocalTrack = track;
                }
            }

            if (created.Fec != null)
            {
                _fecPayloadTypes.CommitOffer(created.Fec);
            }

            foreach (var direction in created.Directions)
            {
                var track = direction.Track;
                if (ReferenceEquals(direction.Stream.LocalTrack, track) &&
                    track.StreamStatus == direction.FromStatus &&
                    track.StreamStatusBeforeAnswer == direction.FromStatusBeforeAnswer &&
                    track.ApplicationStreamStatus == direction.FromApplicationStatus)
                {
                    track.StreamStatus = direction.Status;
                    track.StreamStatusBeforeAnswer = direction.StatusBeforeAnswer;
                }
            }

            // The IDs and URIs the SDP gives the local tracks' header extensions are the ones they send with.
            if (created.HeaderExtensions != null)
            {
                foreach (var choice in created.HeaderExtensions)
                {
                    choice.Extension.Id = choice.Id;
                    choice.Extension.Uri = choice.Uri;
                }
            }

            if (created.LocalKeys != null)
            {
                InstallLocalKeys(created.LocalKeys);
            }

            // The remote answer to an offer is negotiated against the formats the offer had.
            foreach (var (stream, offered) in created.OfferedFormats)
            {
                stream.OfferedFormats = offered;
            }

            var formatsChanged = new List<MediaStream>();
            foreach (var formats in created.Formats)
            {
                if (ApplyAnswerFormats(formats))
                {
                    formatsChanged.Add(formats.Stream);
                }
            }

            if (created.Type == SdpType.offer)
            {
                _isLocalOfferSet = true;
            }

            _isRemoteOfferPending = false;

            foreach (var stream in formatsChanged)
            {
                (stream as AudioStream)?.CheckAudioFormatsNegotiation();
                (stream as VideoStream)?.CheckVideoFormatsNegotiation();
            }
        }

        /// <summary>
        /// For an answer that codec preferences set after the remote offer chose the codecs of: the codecs a stream's
        /// m-line has in it, if they differ from the ones the offer agreed (W3C WebRTC section 4.4.2, RFC 9429 section
        /// 5.3.1). They're kept with the answer, for <see cref="ApplyAnswerFormats"/>.
        /// </summary>
        /// <param name="stream">The stream.</param>
        /// <param name="track">The local track the answer has for it.</param>
        /// <returns>The formats, or null to keep the track's.</returns>
        private protected AnswerFormats GetAnswerFormats(MediaStream stream, MediaStreamTrack track)
        {
            var agreement = stream.OfferAgreement;
            if (agreement == null || !ReferenceEquals(stream.LocalTrack, track) || stream.RejectedInAnswer)
            {
                return null;
            }

            var preferences = SdpCodecPreferences.Current(stream.CodecPreferences, track.SupportedCapabilities);
            if (SdpCodecPreferences.AreSame(preferences, agreement.CodecPreferences))
            {
                return null;
            }

            var chosen = SdpNegotiator.ChooseAnswerFormats(agreement, stream.MediaType, preferences);
            if (chosen == null)
            {
                // RFC 9429 section 5.3.1 would reject the m-line, which the offer has already been applied as
                // accepting.
                logger.LogWarning("The {MediaType} codec preferences have none of the remote offer's codecs, so the answer has the ones it agreed.", stream.MediaType);
                return null;
            }

            return new AnswerFormats { Stream = stream, Track = track, FromFormats = track.Capabilities, Chosen = chosen };
        }

        /// <summary>
        /// Gives a stream the formats an answer chose for it, now it's set as the local description, if the local
        /// track still has the ones it had when the answer was created: the remote and local tracks' formats, the
        /// RTP event payload ID, the RTCP clock rate, the resend buffer and the codec video FEC protects. The next
        /// send picks its format from them (RFC 3264 section 7).
        /// </summary>
        /// <returns>True if the formats were changed.</returns>
        private bool ApplyAnswerFormats(AnswerFormats formats)
        {
            var stream = formats.Stream;
            var chosen = formats.Chosen;

            if (!ReferenceEquals(stream.LocalTrack, formats.Track) || !ReferenceEquals(formats.Track.Capabilities, formats.FromFormats))
            {
                return false;
            }

            formats.Track.Capabilities = chosen.LocalFormats;
            if (stream.RemoteTrack != null)
            {
                stream.RemoteTrack.Capabilities = chosen.RemoteFormats;
            }

            if (chosen.NegotiatedRtpEventPayloadID.HasValue)
            {
                stream.NegotiatedRtpEventPayloadID = chosen.NegotiatedRtpEventPayloadID.Value;
            }

            stream.SetRtcpRtpClockRate(chosen.RemoteFormats);
            stream.ConfigureResendBuffer(chosen.RemoteFormats);
            stream.ConfigureLossFeedback(chosen.RemoteFormats);

            // ULPFEC protects the first video codec agreed (SdpNegotiator), which the preferences can change.
            var fecEncoder = stream.FecEncoder;
            if (fecEncoder != null)
            {
                foreach (var format in chosen.RemoteFormats)
                {
                    if (format.IsVideoMediaCodec)
                    {
                        if (format.ID != fecEncoder.MediaPayloadType)
                        {
                            stream.EnableUlpfec(fecEncoder.RedPayloadType, fecEncoder.UlpfecPayloadType, format.ID, formats.Track.FecConfig);
                        }
                        break;
                    }
                }
            }

            stream.ResetSendingFormat();

            logger.LogDebug("The answer's {MediaType} codecs, chosen by codec preferences set after the offer, are {Codecs}.",
                stream.MediaType, string.Join(", ", chosen.LocalFormats.Select(x => x.Rtpmap)));

            return true;
        }

        /// <summary>
        /// The last offer or answer created, if the SDP is it: the object it was handed over as, which the
        /// application may have added to, or the same SDP. Otherwise null, with a warning logged.
        /// </summary>
        private protected CreatedDescription GetLastCreated(SdpType sdpType, SDP sessionDescription)
        {
            var created = sdpType == SdpType.offer ? _lastCreatedOffer : _lastCreatedAnswer;

            if (created != null && sessionDescription != null &&
                (ReferenceEquals(created.Description, sessionDescription) || sessionDescription.ToString() == created.Sdp))
            {
                return created;
            }

            string method = sdpType == SdpType.offer ? nameof(CreateOffer) : nameof(CreateAnswer);
            logger.LogWarning("The local {SdpType} isn't the one last created by {Method}, so it can't be set.", sdpType, method);
            DescriptionFailed(SetDescriptionResultEnum.LocalDescriptionModified, $"The {sdpType} isn't the one last created by {method}.");
            return null;
        }

        /// <summary>
        /// Forgets the last offer and answer created once an answer completes the exchange (W3C WebRTC section
        /// 4.4.1.4), so one created before it can't be set after it with what it would have changed.
        /// </summary>
        private protected void ClearLastCreatedDescriptions()
        {
            _lastCreatedOffer = null;
            _lastCreatedAnswer = null;
            _isLocalOfferSet = false;
        }

        /// <summary>
        /// Creates an SDP offer from the session's local media tracks, to send to a remote user agent. Creating
        /// it changes nothing: <see cref="SetLocalDescription(SdpType, SDP)"/> makes it the session's own offer,
        /// as WebRTC's setLocalDescription does (RFC 9429 section 4.1.8).
        /// </summary>
        /// <param name="connectionAddress">Optional. If specified this IP address
        /// will be used as the address advertised in the SDP offer. If not provided
        /// the kernel routing table will be used to determine the local IP address used
        /// for Internet access. Any and IPv6Any are special cases. If they are set the respective
        /// Internet facing IPv4 or IPv6 address will be used. A TURN relay or STUN server
        /// reflexive address set on the media streams takes precedence over it.</param>
        /// <returns>The SDP offer, or null if the session has no local track to offer.</returns>
        /// <remarks>What the offer changes once it's set is kept with it: a local track an earlier exchange
        /// left inactive goes back to the direction the application last set with
        /// <see cref="SetMediaStreamStatus"/>, or its default direction (one the application set inactive
        /// stays inactive), a stream with only a remote track gets a local track (inactive, or recvonly on a
        /// peer connection whose application removed the stream's track), video tracks get their FEC payload
        /// types, and with SDES the offer's keys are set up.
        /// Only the version in the SDP's origin (o=) line changes now: it goes up by one whenever the SDP
        /// differs from the last one this session generated, offer or answer, and stays the same when it
        /// doesn't (RFC 3264 section 8).</remarks>
        public virtual SDP CreateOffer(IPAddress connectionAddress = null)
        {
            if (
                (AudioStream == null || AudioStream.LocalTrack == null) &&
                (VideoStream == null || VideoStream.LocalTrack == null) &&
                (TextStream == null || TextStream.LocalTrack == null)
                )
            {
                logger.LogWarning("No local media tracks available for create offer.");
                return null;
            }
            else
            {
                var created = DraftOffer(GetRtpPortForSessionDescription, out var buildStreams);
                var sdpConnectionAddress = GetSdpConnectionAddress(connectionAddress, null);

                BuildSessionDescription(SdpType.offer, buildStreams, created, sdpConnectionAddress);

                _lastCreatedOffer = created;
                return created.Description;
            }
        }

        /// <summary>
        /// Creates an SDP answer to the remote offer, which must have been set first with
        /// <see cref="SetRemoteDescription(SdpType, SDP)"/>. Creating it changes nothing:
        /// <see cref="SetLocalDescription(SdpType, SDP)"/> makes it the session's own answer, as WebRTC's
        /// setLocalDescription does (RFC 9429 section 4.1.9).
        /// </summary>
        /// <param name="connectionAddress">Optional. If set this address will be used as
        /// the SDP Connection address. If not specified the Operating System routing table
        /// will be used to lookup the address used to connect to the SDP connection address
        /// from the remote offer. Any and IPv6Any are special cases. If they are set the respective
        /// Internet facing IPv4 or IPv6 address will be used. A TURN relay or STUN server
        /// reflexive address set on the media streams takes precedence over it.</param>
        /// <returns>The SDP answer.</returns>
        /// <exception cref="ApplicationException">No remote description has been set.</exception>
        /// <remarks>As specified in https://tools.ietf.org/html/rfc3264#section-6.1.
        ///  "If the answerer has no media formats in common for a particular
        ///   offered stream, the answerer MUST reject that media stream by setting
        ///   the port to zero."
        /// With SDES (<see cref="RtpSessionConfig.UseSdpCryptoNegotiation"/>) it's the answer
        /// that completes the key exchange for an offer: setting the remote offer takes its keys,
        /// and setting this answer adds ours, after which the media streams' security contexts are ready.
        /// </remarks>
        public virtual SDP CreateAnswer(IPAddress connectionAddress)
        {
            if (RemoteDescription == null)
            {
                throw new ApplicationException("The remote description is not set, cannot create SDP answer.");
            }
            else
            {
                var offer = RemoteDescription;

                int currentAudioStreamCount = 0;
                int currentVideoStreamCount = 0;
                int currentTextStreamCount = 0;
                MediaStream currentMediaStream;

                List<MediaStream> mediaStreams = new List<MediaStream>();

                // Our stream for each of the offer's m-lines, in the offer's order, which the answer's must
                // match. Setting the offer made a stream for each, so none is made here.
                foreach (var announcement in offer.Media)
                {
                    currentMediaStream = null;

                    if (announcement.Media == SDPMediaTypesEnum.audio)
                    {
                        currentMediaStream = GetMediaStream(SDPMediaTypesEnum.audio, currentAudioStreamCount++);
                    }
                    else if (announcement.Media == SDPMediaTypesEnum.video)
                    {
                        currentMediaStream = GetMediaStream(SDPMediaTypesEnum.video, currentVideoStreamCount++);
                    }
                    else if (announcement.Media == SDPMediaTypesEnum.text)
                    {
                        currentMediaStream = GetMediaStream(SDPMediaTypesEnum.text, currentTextStreamCount++);
                    }

                    if (currentMediaStream != null && currentMediaStream.LocalTrack != null)
                    {
                        mediaStreams.Add(currentMediaStream);
                    }
                }

                var sdpConnectionAddress = GetSdpConnectionAddress(
                    connectionAddress,
                    offer.Connection?.ConnectionAddress != null ? IPAddress.Parse(offer.Connection.ConnectionAddress) : null);

                var buildStreams = mediaStreams.Select(x => SdpBuildStream.Take(x, GetRtpPortForSessionDescription(x))).ToList();
                var created = new CreatedDescription { Type = SdpType.answer };

                BuildSessionDescription(SdpType.answer, buildStreams, created, sdpConnectionAddress, offer);

                _lastCreatedAnswer = created;
                return created.Description;
            }
        }

        /// <summary>
        /// Sets an offer or answer this session created as its own, when it's sent: the changes creating it
        /// worked out are made now, as WebRTC's setLocalDescription makes them (RFC 9429 sections 4.1.8 and
        /// 4.1.9). With SDES, setting the answer to a remote offer completes the key exchange.
        /// </summary>
        /// <param name="sdpType">Whether it's an offer or an answer.</param>
        /// <param name="sessionDescription">The SDP the last <see cref="CreateOffer(IPAddress)"/> or
        /// <see cref="CreateAnswer(IPAddress)"/> returned. What the application adds to it before sending it
        /// is sent, but changes nothing here.</param>
        /// <returns>OK, or <see cref="SetDescriptionResultEnum.LocalDescriptionModified"/> if it isn't the
        /// offer or answer last created, which changes nothing. An answer completes the exchange, after which
        /// neither the offer nor the answer created before it can be set.</returns>
        public virtual SetDescriptionResultEnum SetLocalDescription(SdpType sdpType, SDP sessionDescription)
            => RecordDescription(true, sdpType == SdpType.offer ? RTCSdpType.offer : RTCSdpType.answer,
                () => sessionDescription?.ToString(), () => SetCreatedDescription(sdpType, sessionDescription));

        private SetDescriptionResultEnum SetCreatedDescription(SdpType sdpType, SDP sessionDescription)
        {
            var created = GetLastCreated(sdpType, sessionDescription);

            if (created == null)
            {
                return SetDescriptionResultEnum.LocalDescriptionModified;
            }

            ApplyCreatedDescription(created);

            if (sdpType == SdpType.answer)
            {
                ClearLastCreatedDescriptions();
            }

            return SetDescriptionResultEnum.OK;
        }

        /// <summary>
        /// Attempts to get the IP address to use in the SDP offer or answer. In order of precedence:
        /// a TURN relay address, a STUN server reflexive address, the address the application
        /// supplied, and for an answer the local address the OS routes to the offer's address by.
        /// </summary>
        /// <param name="connectionAddress">An optional connection address supplied by the calling application.
        /// Any and IPv6Any don't name an address, so they are left for the SDP to resolve.</param>
        /// <param name="offerConnectionAddress">If the address was triggered by an SDP offer this is the connection address of the remote peer.</param>
        /// <returns>The IP address to use in the SDP.</returns>
        private IPAddress GetSdpConnectionAddress(IPAddress connectionAddress, IPAddress offerConnectionAddress)
        {
            IPAddress sdpConnectionAddress = null;

            // If a relay endpoint has been set on any of this session's media streams it takes precedence and
            // will be used in the SDP offers and answers.
            var relayEndPoint = GetFirstRelayEndPointFromMediaStreams();
            if (relayEndPoint != null && relayEndPoint.RemotePeerRelayEndPoint != null)
            {
                sdpConnectionAddress = relayEndPoint.RemotePeerRelayEndPoint.Address;
            }

            // IF a STUN server has been used to get the RTP channel's server reflexive address use that.
            if (sdpConnectionAddress == null)
            {
                var rtpSrflxEndPoint = GetFirstRTPSrflxEndPointFromMediaStreams();
                if (rtpSrflxEndPoint != null)
                {
                    sdpConnectionAddress = rtpSrflxEndPoint.Address;
                }
            }

            // An address the application supplied comes before the OS routing lookup, so an answer
            // advertises a public address it's given (SIPUserAgent.Answer's publicIpAddress) rather
            // than the private one the OS would use to reach the offerer.
            if (sdpConnectionAddress == null && connectionAddress != null &&
                !IPAddress.Any.Equals(connectionAddress) && !IPAddress.IPv6Any.Equals(connectionAddress))
            {
                sdpConnectionAddress = connectionAddress;
            }

            if (sdpConnectionAddress == null)
            {
                // No specific connection address supplied. Lookup the local address to connect to the offer address.
                if (offerConnectionAddress != null && !IPAddress.Any.Equals(offerConnectionAddress) && !IPAddress.IPv6Any.Equals(offerConnectionAddress))
                {
                    sdpConnectionAddress = NetServices.GetLocalAddressForRemote(offerConnectionAddress);
                }
            }

            return sdpConnectionAddress ?? connectionAddress;
        }

        protected virtual AudioStream GetOrCreateAudioStream(int index)
        {
            if (index < AudioStreamList.Count)
            {
                // We ask too fast a new AudioStram ...
                return AudioStreamList[index];
            }
            else if (index == AudioStreamList.Count)
            {
                AudioStream audioStream = new AudioStream(rtpSessionConfig, index);
                audioStream.MediaInsertionOrder = Interlocked.Increment(ref m_nextMediaInsertionOrder);
                AudioStreamList.Add(audioStream);
                return audioStream;
            }
            return null;
        }

        protected virtual VideoStream GetOrCreateVideoStream(int index)
        {
            if (index < VideoStreamList.Count)
            {
                // We ask too fast a new AudioStram ...
                return VideoStreamList[index];
            }
            else if (index == VideoStreamList.Count)
            {
                VideoStream videoStream = new VideoStream(rtpSessionConfig, index);
                videoStream.MediaInsertionOrder = Interlocked.Increment(ref m_nextMediaInsertionOrder);
                VideoStreamList.Add(videoStream);
                return videoStream;
            }
            return null;
        }

        protected virtual TextStream GetOrCreateTextStream(int index)
        {
            if (index < TextStreamList.Count)
            {
                return TextStreamList[index];
            }
            else if (index == TextStreamList.Count)
            {
                TextStream textStream = new TextStream(rtpSessionConfig, index);
                textStream.MediaInsertionOrder = Interlocked.Increment(ref m_nextMediaInsertionOrder);
                TextStreamList.Add(textStream);
                return textStream;
            }
            return null;
        }

        /// <summary>
        /// Sets the remote SDP description for this session.
        /// </summary>
        /// <param name="sdpType">Whether the remote SDP is an offer or answer.</param>
        /// <param name="sessionDescription">The SDP that will be set as the remote description.</param>
        /// <returns>If successful an OK enum result. If not an enum result indicating the failure cause.</returns>
        /// <remarks>
        /// A remote offer is negotiated against the formats each local track supports, and a remote
        /// answer against the formats we offered. The formats agreed replace the track's
        /// <see cref="MediaStreamTrack.Capabilities"/>; what the track supports stays as it was, so a
        /// format or RTCP feedback type one exchange left out can be agreed again in the next.
        /// A description that fails changes nothing in the media streams, so a call goes on as it was, as
        /// RFC 3261 section 14.1 requires after a rejected re-INVITE. That includes
        /// one that leaves a stream with no format in common
        /// (<see cref="SetDescriptionResultEnum.AudioIncompatible"/>,
        /// <see cref="SetDescriptionResultEnum.VideoIncompatible"/> or
        /// <see cref="SetDescriptionResultEnum.TextIncompatible"/>), SDES crypto that can't be used
        /// (<see cref="SetDescriptionResultEnum.CryptoNegotiationFailed"/>), and a connection address or
        /// FEC payload types that don't fit (<see cref="SetDescriptionResultEnum.Error"/>), whichever
        /// m-line it's on. Nothing is applied until the whole description has been checked.
        /// With SDES (<see cref="RtpSessionConfig.UseSdpCryptoNegotiation"/>) setting a remote offer
        /// only takes the remote party's keys: the media streams' security contexts are ready once the answer
        /// from <see cref="CreateAnswer(IPAddress)"/> is set with <see cref="SetLocalDescription(SdpType, SDP)"/>,
        /// which adds ours. Setting a remote answer completes
        /// the exchange, since our keys went in the offer. A re-offer may change the keys or the crypto
        /// suite (RFC 4568 section 7.1.4).
        /// An audio stream that can send DTMF keeps a telephone-event format after negotiation even
        /// when the remote party didn't list one, so it's ready to send DTMF and offers it again on
        /// a re-offer. An answer may list a format the offer didn't (RFC 3264 section 6.1). It isn't
        /// kept for a track with <see cref="MediaStreamTrack.NoDtmfSupport"/> set, or when another
        /// negotiated format already uses its payload ID.
        /// </remarks>
        public virtual SetDescriptionResultEnum SetRemoteDescription(SdpType sdpType, SDP sessionDescription)
        {
            if (sessionDescription == null)
            {
                throw new ArgumentNullException("sessionDescription", "The session description cannot be null for SetRemoteDescription.");
            }

            return RecordDescription(false, sdpType == SdpType.offer ? RTCSdpType.offer : RTCSdpType.answer,
                () => SdpDescriptionRecorder.GetReceivedText(sessionDescription), () => SetRemoteDescriptionCore(sdpType, sessionDescription));
        }

        /// <summary>
        /// Sets a remote description as <see cref="SetRemoteDescription(SdpType, SDP)"/> does, for a caller that
        /// raises <see cref="OnDescriptionSet"/> itself.
        /// </summary>
        private protected SetDescriptionResultEnum SetRemoteDescriptionCore(SdpType sdpType, SDP sessionDescription)
        {
            if (sdpType == SdpType.answer && _lastCreatedOffer != null && !_isLocalOfferSet)
            {
                // An offer was created since the last exchange but none was set, so the answer is to an offer
                // the session hasn't made its own: creating an offer changes nothing until it's set.
                logger.LogWarning("The remote answer can't be set: no offer has been set with {Method} since the last exchange.", nameof(SetLocalDescription));
                return DescriptionFailed(SetDescriptionResultEnum.WrongSignalingState, "No offer has been set since the last exchange.");
            }

            // Negotiate, then apply (docs/sdp-negotiation-refactor.md, section 2.1). Everything that can make
            // the description fail is decided first, against a snapshot of the streams, so a description that
            // fails changes nothing (RFC 3261 section 14.1, RFC 9429 section 5.9).
            SdpNegotiationResult negotiation;

            try
            {
                negotiation = SdpNegotiator.Negotiate(sdpType, sessionDescription, TakeNegotiationSnapshot());
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception negotiating the remote {SdpType}. {ErrorMessage}", sdpType, excp.Message);
                return DescriptionFailed(SetDescriptionResultEnum.Error, excp.Message);
            }

            if (!negotiation.Succeeded)
            {
                logger.LogWarning("Remote {SdpType} rejected with {Result}: {Reason}", sdpType, negotiation.Result, negotiation.FailureReason);
                return DescriptionFailed(negotiation.Result, negotiation.FailureReason);
            }

            _descriptionRecorder.SetNegotiation(negotiation);

            if (sdpType == SdpType.answer)
            {
                // The answer completes the exchange (W3C WebRTC section 4.4.1.4), before the events applying it
                // raises, whose handlers may create the next offer.
                ClearLastCreatedDescriptions();
            }

            try
            {
                return ApplyNegotiation(sdpType, sessionDescription, negotiation);
            }
            catch (Exception excp)
            {
                // Nothing the remote party sent makes applying fail: the negotiator has checked it. This is for
                // a fault, or an exception from an application's handler for one of the events raised.
                logger.LogError(excp, "Exception in RTPSession SetRemoteDescription. {ErrorMessage}.", excp.Message);
                return DescriptionFailed(SetDescriptionResultEnum.Error, excp.Message);
            }
        }

        /// <summary>
        /// Sets a description and raises <see cref="OnDescriptionSet"/> for it: each public and internal way of
        /// setting one goes through this once (<see cref="SdpDescriptionRecorder.Record"/>).
        /// </summary>
        private protected SetDescriptionResultEnum RecordDescription(bool isLocal, RTCSdpType type, Func<string> getSdp,
            Func<SetDescriptionResultEnum> set) => _descriptionRecorder.Record(this, isLocal, type, getSdp, set);

        /// <summary>The SDP of the description being set, for its record, where the call worked it out.</summary>
        private protected void RecordDescriptionSdp(string sdp) => _descriptionRecorder.SetSdp(sdp);

        /// <summary>Notes why the description being set fails, for its record, and returns the result.</summary>
        private protected SetDescriptionResultEnum DescriptionFailed(SetDescriptionResultEnum result, string reason)
        {
            _descriptionRecorder.SetFailureReason(reason);
            return result;
        }

        /// <summary>
        /// Our side of a negotiation: what <see cref="SdpNegotiator"/> decides from.
        /// </summary>
        internal SdpNegotiationSnapshot TakeNegotiationSnapshot()
        {
            var snapshot = SdpNegotiationSnapshot.Take(rtpSessionConfig, SrtpCryptoSuites, AudioStreamList, VideoStreamList, TextStreamList, _fecPayloadTypes);
            snapshot.IsWebRtc = NegotiatesAsWebRtc;
            return snapshot;
        }

        /// <summary>
        /// Whether descriptions are negotiated by WebRTC's rules (RFC 9429) rather than SIP's: see
        /// <see cref="SdpNegotiationSnapshot.IsWebRtc"/>.
        /// </summary>
        private protected virtual bool NegotiatesAsWebRtc => false;

        /// <summary>
        /// Installs a negotiation that succeeded, in the order of section 2.1 of
        /// docs/sdp-negotiation-refactor.md: the streams, remote tracks and MIDs; each stream's formats,
        /// RTP event IDs, direction, destinations and FEC, and the format it sends; the video FEC payload
        /// types; SDES keys; RTCP for the streams no longer used; then the remote description and the events.
        /// </summary>
        private SetDescriptionResultEnum ApplyNegotiation(SdpType sdpType, SDP sessionDescription, SdpNegotiationResult negotiation)
        {
            // The stream for each m-line, made for one that's new, before anything else changes.
            var streams = new List<MediaStream>(negotiation.Media.Count);

            foreach (var media in negotiation.Media)
            {
                var stream = GetOrCreateMediaStream(media.Kind, media.StreamIndex);

                // An application adding a track between the snapshot and here.
                bool changed = media.Stream == null
                    ? stream?.LocalTrack != null
                    : !ReferenceEquals(stream, media.Stream.Stream);

                if (stream == null || changed)
                {
                    logger.LogError("The {MediaType} stream {Index} changed while the remote {SdpType} was being negotiated.", media.Kind, media.StreamIndex, sdpType);
                    return DescriptionFailed(SetDescriptionResultEnum.Error, $"The {media.Kind} stream {media.StreamIndex} changed while the description was being negotiated.");
                }

                streams.Add(stream);
            }

            // Remote tracks and MIDs. A stream no m-line is matched to has no remote track.
            var matched = new HashSet<MediaStream>(streams);
            foreach (var stream in GetAllMediaStreams().Where(s => !matched.Contains(s)))
            {
                stream.RemoteTrack = null;
                stream.RejectedInAnswer = false;
            }

            for (int i = 0; i < streams.Count; i++)
            {
                var media = negotiation.Media[i];
                var announcement = sessionDescription.Media[media.RemoteIndex];

                var remoteTrack = new MediaStreamTrack(media.Kind, true, announcement.MediaFormats.Values.ToList(),
                    announcement.MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv, announcement.SsrcAttributes, announcement.HeaderExtensions);
                remoteTrack.Capabilities = media.RemoteFormats;
                remoteTrack.StreamStatus = media.RemoteStatus;

                streams[i].RemoteTrack = remoteTrack;
                streams[i].MediaID = media.MediaID;
                streams[i].RejectedInAnswer = media.Rejected || media.Declined;
            }

            // Each stream's formats, RTP event IDs, direction, destinations and FEC, then the format it sends.
            var declined = new HashSet<MediaStream>();

            for (int i = 0; i < streams.Count; i++)
            {
                if (!ApplyStreamNegotiation(streams[i], negotiation.Media[i], sessionDescription))
                {
                    declined.Add(streams[i]);
                }
            }

            // A video stream the description doesn't have stops FEC and picks its send format again.
            foreach (var videoStream in VideoStreamList.Where(s => s.RemoteTrack == null))
            {
                videoStream.DisableUlpfec("Remote description omitted the video stream.");
                videoStream.ResetSendingFormat();
            }

            // The video FEC payload types the negotiation checked and recorded.
            _fecPayloadTypes.Adopt(negotiation.Fec);

            // SDES (RFC 4568). For a remote offer the keys are completed by our answer.
            bool drainPendingPackets = false;

            for (int i = 0; i < streams.Count; i++)
            {
                var crypto = negotiation.Media[i].Crypto;
                var stream = streams[i];

                if (crypto.Mode == SdpCryptoMode.PlainRtp)
                {
                    stream.UsePlainRtp();
                    drainPendingPackets = true;
                }
                else if (crypto.Mode == SdpCryptoMode.Srtp)
                {
                    stream.UseSrtp();
                    stream.UsesSecureProfile = crypto.UsesSecureProfile;
                }

                if (crypto.TakesRemoteKeys)
                {
                    var securityDescriptions = sessionDescription.Media[negotiation.Media[i].RemoteIndex].SecurityDescriptions;
                    var srtpHandler = stream.GetOrCreateSrtpHandler();

                    if (sdpType == SdpType.offer)
                    {
                        srtpHandler.AcceptRemoteOffer(securityDescriptions);
                    }
                    else
                    {
                        srtpHandler.AcceptRemoteAnswer(securityDescriptions, crypto.Local, crypto.Remote, crypto.Context);
                        stream.SetSecurityContext(srtpHandler.ProtectRTP, srtpHandler.UnprotectRTP, srtpHandler.ProtectRTCP, srtpHandler.UnprotectRTCP);
                        drainPendingPackets = true;
                    }
                }
            }

            // RFC 3264 section 8.2: "Removal of a media stream implies that media is no longer sent for that
            // stream [...] In the case of RTP, RTCP transmission also ceases, as does processing of any
            // received RTCP packets." A declined or inactive stream's RTCP session is closed, so its
            // inactivity timer doesn't end the whole call. Closing sends an RTCP BYE (RFC 3550 section 6.3.7).
            for (int i = 0; i < streams.Count; i++)
            {
                if (negotiation.Media[i].CloseRtcp)
                {
                    CloseRtcpSession(streams[i]);
                }
            }

            // RFC 3264 section 6: an answer has an m-line for each of the offer's, declining one with port
            // zero. Some leave the line out instead (LiveKit's SIP answers an audio and text offer with audio
            // alone), so a stream of ours the answer doesn't mention is declined, as with port zero.
            // Otherwise, with SDES, the left-out stream waits for keys that never come, and the session holds
            // back everything it receives, the other streams' media included.
            foreach (var omitted in negotiation.Omitted)
            {
                var stream = omitted.Stream;
                logger.LogWarning("Remote party's answer left out the {MediaType} stream, taken as declined.", stream.MediaType);

                if (stream.LocalTrack != null)
                {
                    stream.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;
                }

                declined.Add(stream);
                CloseRtcpSession(stream);
                drainPendingPackets = true;
            }

            // A stream with neither track has nothing to report on.
            foreach (var stream in GetAllMediaStreams().Where(s => s.RemoteTrack == null && s.LocalTrack == null))
            {
                CloseRtcpSession(stream);
            }

            if (drainPendingPackets)
            {
                DrainPendingSecurePackets();
            }

            // The remote description, then the events. A declined stream agreed no formats, so it doesn't
            // report any.
            RequireRenegotiation = false;
            RemoteDescription = sessionDescription;
            _isRemoteOfferPending = sdpType == SdpType.offer;

            foreach (var audioStream in AudioStreamList.Where(s => !declined.Contains(s)))
            {
                audioStream.CheckAudioFormatsNegotiation();
            }

            foreach (var videoStream in VideoStreamList.Where(s => !declined.Contains(s)))
            {
                videoStream.CheckVideoFormatsNegotiation();
            }

            foreach (var textStream in TextStreamList.Where(s => !declined.Contains(s)))
            {
                textStream.CheckTextFormatsNegotiation();
            }

            OnRemoteDescriptionApplied(sessionDescription);
            OnRemoteDescriptionChanged?.Invoke(RemoteDescription);

            return SetDescriptionResultEnum.OK;
        }

        /// <summary>
        /// Installs what a negotiation agreed for one stream: its local track's formats, RTP event IDs,
        /// direction and destinations, its FEC, and the format it sends. A stream with no local track gets a
        /// placeholder with the formats negotiation gave it (<see cref="CreatePlaceholderTrack"/>).
        /// </summary>
        /// <param name="stream">The stream the m-line is matched to. Its remote track is already set.</param>
        /// <param name="media">What negotiation agreed for the m-line.</param>
        /// <param name="sessionDescription">The remote description.</param>
        /// <returns>False if the m-line is declined (port 0) or our answer rejects it.</returns>
        private bool ApplyStreamNegotiation(MediaStream stream, SdpMediaNegotiation media, SDP sessionDescription)
        {
            // What a remote offer agreed before the codec preferences, for an answer created with others.
            stream.OfferAgreement = media.Declined || media.Rejected ? null : media.OfferAgreement;

            if (media.Declined || media.Rejected)
            {
                // RFC 3264 section 6: port zero declines the stream, the remote party's or ours in the
                // answer. Its formats are kept, so a later offer can offer it again (RFC 3264 section 8).
                if (media.Declined)
                {
                    logger.LogDebug("Remote party declined the {MediaType} stream (port 0).", stream.MediaType);
                }
                else
                {
                    logger.LogWarning("The remote offer's {MediaType} m-line can't be taken ({Reason}), so the answer rejects it.", stream.MediaType, media.RejectReason);
                }

                if (media.CreatesLocalTrack)
                {
                    stream.LocalTrack = CreatePlaceholderTrack(media);
                }

                SetLocalStatus(stream.LocalTrack, media);

                if (stream.MediaType == SDPMediaTypesEnum.video)
                {
                    stream.DisableUlpfec(media.Declined ? "Remote party declined the video stream." : "The video stream is rejected.");
                }

                return false;
            }

            if (media.CreatesLocalTrack)
            {
                stream.LocalTrack = CreatePlaceholderTrack(media);
            }

            if (!media.CreatesLocalTrack || media.LocalStatus != MediaStreamStatusEnum.Inactive)
            {
                // A placeholder that receives (WebRTC, recvonly) needs what a stream made for a track of the
                // application's has, to take the remote party's media: the RTP channel, the RTCP session, and the
                // destination and security context of the primary stream.
                if (stream.LocalTrack.IsPlaceholder && media.LocalStatus != MediaStreamStatusEnum.Inactive && !stream.HasRtpChannel())
                {
                    InitIPEndPointAndSecurityContext(stream);
                    InitMediaStream(stream);
                }

                stream.LocalTrack.Capabilities = media.LocalFormats;

                // The reporting session needs the RTP clock rate to pair the NTP and RTP timestamps in its
                // sender reports and to measure jitter in RTP units.
                stream.SetRtcpRtpClockRate(media.RemoteFormats);
                stream.ConfigureResendBuffer(media.RemoteFormats);
                stream.ConfigureLossFeedback(media.RemoteFormats);

                if (media.NegotiatedRtpEventPayloadID.HasValue)
                {
                    stream.NegotiatedRtpEventPayloadID = media.NegotiatedRtpEventPayloadID.Value;
                }

                if (media.OfferedRtpEventPayloadID.HasValue)
                {
                    stream.OfferedRtpEventPayloadID = media.OfferedRtpEventPayloadID.Value;
                }

                SetLocalStatus(stream.LocalTrack, media);

                var announcement = sessionDescription.Media[media.RemoteIndex];
                if (announcement.Port < IPEndPoint.MinPort || announcement.Port > IPEndPoint.MaxPort)
                {
                    // The destination's port is left as "9", ignore, to be set some other way, such as by ICE
                    // or the first RTP packet received.
                    logger.LogWarning("Remote {SdpMediaType} announcement contained an invalid port number {Port}.", media.Kind, announcement.Port);
                }

                // With ICE the ICE layer sets the destination once it's connected, and the negotiator leaves
                // it alone on renegotiation. For SIP the SDP's address is the destination.
                if (media.DestinationEndPoint != null)
                {
                    stream.DestinationEndPoint = media.DestinationEndPoint;
                }

                if (media.ControlDestinationEndPoint != null)
                {
                    stream.ControlDestinationEndPoint = media.ControlDestinationEndPoint;
                }

                logger.LogDebug("Setting remote {SdpMediaType} track with sdp destination {DestinationEndPoint} and control destination {ControlDestinationEndPoint}.", stream.MediaType, stream.DestinationEndPoint, stream.ControlDestinationEndPoint);
            }

            if (stream.MediaType == SDPMediaTypesEnum.video)
            {
                if (media.Fec != null)
                {
                    stream.EnableUlpfec(media.Fec.RedPayloadType, media.Fec.UlpfecPayloadType, media.Fec.MediaPayloadType, stream.LocalTrack.FecConfig);
                }
                else
                {
                    stream.DisableUlpfec("Video track did not negotiate active RED and ULPFEC protection.");
                }
            }

            // The next send picks its format from what this exchange agreed (RFC 3264 section 7).
            stream.ResetSendingFormat();

            return true;
        }

        /// <summary>
        /// The local track for a remote m-line no local track was there for, with the formats negotiation gave
        /// it: recvonly for WebRTC audio and video, as the transceiver W3C WebRTC creates for it, otherwise inactive
        /// (<see cref="SdpNegotiator.GetPlaceholderStatus"/>), narrowed as the remote description leaves it. A
        /// track the application adds takes its place (<see cref="AddLocalTrack"/>).
        /// </summary>
        private MediaStreamTrack CreatePlaceholderTrack(SdpMediaNegotiation media) =>
            new MediaStreamTrack(media.Kind, false, media.LocalFormats.ToList(), SdpNegotiator.GetPlaceholderStatus(NegotiatesAsWebRtc, media.Kind))
            {
                IsPlaceholder = true,
                StreamStatus = media.LocalStatus,
                StreamStatusBeforeAnswer = media.LocalStatusBeforeAnswer,
            };

        /// <summary>
        /// Sets an answer from a SIP provisional response, such as a 183 Session Progress with early media. This
        /// session takes it as the answer; a WebRTC peer connection takes it as a provisional answer (RFC 9429
        /// section 4.1.10.1), which the final response's answer then completes.
        /// </summary>
        /// <param name="sessionDescription">The SDP from the provisional response.</param>
        internal virtual SetDescriptionResultEnum SetRemoteProvisionalAnswer(SDP sessionDescription)
            => SetRemoteDescription(SdpType.answer, sessionDescription);

        /// <summary>
        /// Takes the provisional answer as the answer, for a final response without SDP after one with early
        /// media. Nothing to do here, where the provisional answer was taken as the answer.
        /// </summary>
        internal virtual SetDescriptionResultEnum ConfirmProvisionalAnswer() => SetDescriptionResultEnum.OK;

        /// <summary>
        /// Withdraws our offer once its re-INVITE has failed, or its answer couldn't be used: the session goes on
        /// as before the re-INVITE (RFC 3261 section 14.1). Nothing to do here, where an offer is only an SDP;
        /// a WebRTC peer connection rolls its outstanding offer back.
        /// </summary>
        internal virtual void RollbackLocalOffer()
        {
        }

        /// <summary>
        /// Called once a remote description has been applied, after <see cref="RemoteDescription"/> is set and
        /// before <see cref="OnRemoteDescriptionChanged"/> is raised, so a handler of that event sees the
        /// whole of it. Not called for a description that fails, which changes nothing.
        /// </summary>
        /// <param name="sessionDescription">The remote description.</param>
        private protected virtual void OnRemoteDescriptionApplied(SDP sessionDescription)
        {
        }

        /// <summary>
        /// Sets a local track's direction, and the one it had before an answer narrowed it, as negotiated.
        /// </summary>
        private static void SetLocalStatus(MediaStreamTrack localTrack, SdpMediaNegotiation media)
        {
            if (localTrack != null)
            {
                localTrack.StreamStatus = media.LocalStatus;
                localTrack.StreamStatusBeforeAnswer = media.LocalStatusBeforeAnswer;
            }
        }

        private void CloseRtcpSession(MediaStream stream)
        {
            if (stream.RtcpSession != null && !stream.RtcpSession.IsClosed)
            {
                logger.LogDebug("Closing RTCP session for {MediaType} stream {Index}, which the remote description doesn't use.", stream.MediaType, stream.Index);
                stream.RtcpSession.Close(null);
            }
        }

        /// <summary>
        /// The stream of the kind at the index, or null if there isn't one. Unlike
        /// <see cref="GetOrCreateMediaStream"/>, it never makes one: only applying a remote description does.
        /// </summary>
        private MediaStream GetMediaStream(SDPMediaTypesEnum kind, int index)
        {
            switch (kind)
            {
                case SDPMediaTypesEnum.audio:
                    return index < AudioStreamList.Count ? AudioStreamList[index] : null;
                case SDPMediaTypesEnum.video:
                    return index < VideoStreamList.Count ? VideoStreamList[index] : null;
                case SDPMediaTypesEnum.text:
                    return index < TextStreamList.Count ? TextStreamList[index] : null;
                default:
                    return null;
            }
        }

        private MediaStream GetOrCreateMediaStream(SDPMediaTypesEnum kind, int index)
        {
            switch (kind)
            {
                case SDPMediaTypesEnum.audio:
                    return GetOrCreateAudioStream(index);
                case SDPMediaTypesEnum.video:
                    return GetOrCreateVideoStream(index);
                case SDPMediaTypesEnum.text:
                    return GetOrCreateTextStream(index);
                default:
                    return null;
            }
        }

        private IEnumerable<MediaStream> GetAllMediaStreams() =>
            AudioStreamList.Concat<MediaStream>(VideoStreamList).Concat(TextStreamList);

        /// <summary>
        /// Sets the stream status on the primary local audio or primary video media track.
        /// </summary>
        /// <param name="kind">The type of the media track. Must be audio or video.</param>
        /// <param name="status">The stream status for the media track. The next offer has it, inactive
        /// included, which holds the call (RFC 3264 section 8.4), and answers allow no more than it. The
        /// track sends at once only as far as the remote party's last description allows (RFC 3264 section
        /// 7): a call it holds isn't sent to until an exchange says so.</param>
        /// <remarks>The next offer or answer gets a new SDP version if this changes it.</remarks>
        public void SetMediaStreamStatus(SDPMediaTypesEnum kind, MediaStreamStatusEnum status)
        {
            MediaStream stream = kind == SDPMediaTypesEnum.audio ? AudioStream :
                kind == SDPMediaTypesEnum.video ? VideoStream :
                kind == SDPMediaTypesEnum.text ? TextStream :
                null;
            var track = stream?.LocalTrack;

            if (track != null)
            {
                // The application's choice replaces whatever an earlier answer narrowed the track from,
                // so it's what the next offer has, inactive included (an inactive offer holds the call, RFC
                // 3264 section 8.4), and what the next offer is answered from. What the track does now is
                // narrowed by the remote party's last description, as an answer narrows it: a remote party
                // that only sends, holding the call, isn't sent to.
                var allowed = stream.RemoteTrack != null
                    ? MediaStreamStatusType.GetAnswerMediaStreamStatus(stream.RemoteTrack.StreamStatus, status)
                    : status;

                track.StreamStatus = allowed;
                track.StreamStatusBeforeAnswer = allowed != status ? status : (MediaStreamStatusEnum?)null;
                track.ApplicationStreamStatus = status;
            }
        }

        /// <summary>
        /// Sets the version in the origin (o=) line of an SDP this session has generated. It's one
        /// greater than the previous SDP's if anything has changed, and the same if nothing has:
        /// RFC 3264 section 8 has an SDP that keeps the version be identical to the SDP with that
        /// version. Offers and answers share the one sequence.
        /// </summary>
        /// <param name="sdp">The complete offer or answer, about to be handed to the application.</param>
        private protected void SetSdpAnnouncementVersion(SDP sdp)
        {
            lock (m_sdpVersionLock)
            {
                sdp.AnnouncementVersion = 0;
                string content = sdp.ToString();

                if (m_lastSdpContent != null && content != m_lastSdpContent)
                {
                    m_sdpAnnouncementVersion++;
                }

                m_lastSdpContent = content;
                sdp.AnnouncementVersion = m_sdpAnnouncementVersion;
            }
        }

        /// <summary>
        /// Used for child classes that require a single RTP channel for all RTP (audio and video)
        /// and RTCP communications.
        /// </summary>
        protected void addSingleTrack(Boolean videoAsPrimary)
        {
            if (videoAsPrimary)
            {
                m_primaryStream = GetNextVideoStreamByLocalTrack();
            }
            else
            {
                m_primaryStream = GetNextAudioStreamByLocalTrack();
            }

            InitMediaStream(m_primaryStream);
        }

        private void InitMediaStream(MediaStream currentMediaStream)
        {
            var rtpChannel = CreateRtpChannel();
            currentMediaStream.AddRtpChannel(rtpChannel);
            CreateRtcpSession(currentMediaStream);
        }

        /// <summary>
        /// Adds a media track to this session. A media track represents an audio or video or text
        /// stream and can be a local (which means we're sending) or remote (which means
        /// we're receiving).
        /// </summary>
        /// <remarks>
        /// A local track goes on the first stream of its kind with no track of the application's, as W3C
        /// WebRTC's addTrack reuses a transceiver that has no track and has never sent: one a remote offer
        /// made for an m-line no track was there for, if it isn't rejected and hasn't been set to send.
        /// Added while that offer waits for our answer, between setting it and creating the answer, the
        /// track is negotiated against the offer as if it had been there when the offer was set, so the
        /// answer sends on that m-line.
        /// </remarks>
        /// <param name="track">The media track to add to the session.</param>
        public virtual void addTrack(MediaStreamTrack track)
        {
            if (track == null)
            {
                return;
            }
            if (track.IsRemote)
            {
                AddRemoteTrack(track);
            }
            else
            {
                AddLocalTrack(track);
            }
        }

        /// <summary>
        /// Removes a media track from this session. A media track represents an audio or video
        /// stream and can be a local (which means we're sending) or remote (which means
        /// we're receiving). A local track's m-line stays in the next offer, in place: for SIP
        /// declined with port 0 (RFC 3264 section 8.2), for a peer connection with the direction
        /// it had without sending, so a sendrecv one is recvonly (W3C WebRTC removeTrack).
        /// </summary>
        /// <param name="track">The media track to remove from the session.</param>
        public virtual bool removeTrack(MediaStreamTrack track)
        {
            if (track == null)
            {
                return false;
            }
            if (track.IsRemote)
            {
                return RemoveRemoteTrack(track);
            }
            else
            {
                return RemoveLocalTrack(track);
            }
        }

        /// <summary>
        /// Removes a local media stream to this session.
        /// </summary>
        /// <param name="track">The local track to remove.</param>
        private bool RemoveLocalTrack(MediaStreamTrack track)
        {
            // TODO - CI - Do we need to do something else ? How to remove an Audio/Video Stream ?

            if (track == null)
            {
                return false;
            }

            if (track.Kind == SDPMediaTypesEnum.audio)
            {
                foreach (var audioStream in AudioStreamList)
                {
                    if (audioStream.LocalTrack == track)
                    {
                        RequireRenegotiation = true;
                        audioStream.StatusWithoutLocalTrack = GetStatusWithoutLocalTrack(track);
                        audioStream.LocalTrack = null;
                        return true;
                    }
                }
            }
            else if (track.Kind == SDPMediaTypesEnum.text)
            {
                foreach (var textStream in TextStreamList)
                {
                    if (textStream.LocalTrack == track)
                    {
                        RequireRenegotiation = true;
                        textStream.StatusWithoutLocalTrack = GetStatusWithoutLocalTrack(track);
                        textStream.LocalTrack = null;
                        return true;
                    }
                }
            }
            else if (track.Kind == SDPMediaTypesEnum.video)
            {
                foreach (var videoStream in VideoStreamList)
                {
                    if (videoStream.LocalTrack == track)
                    {
                        RequireRenegotiation = true;
                        videoStream.StatusWithoutLocalTrack = GetStatusWithoutLocalTrack(track);
                        videoStream.LocalTrack = null;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// The direction a stream's m-line keeps once the application removes its local track. For WebRTC it's
        /// the direction the track had without sending (RFC 9429 section 4.1.3, W3C WebRTC removeTrack): sendrecv
        /// becomes recvonly, so the remote party's media still arrives, and sendonly inactive. The m-line stays
        /// in place, with its mid (RFC 3264 section 8). For SIP it's inactive, which an offer declines with port
        /// 0 (RFC 3264 section 8.2): removing the track removes the stream.
        /// </summary>
        private MediaStreamStatusEnum GetStatusWithoutLocalTrack(MediaStreamTrack removed)
        {
            if (!NegotiatesAsWebRtc)
            {
                return MediaStreamStatusEnum.Inactive;
            }

            var direction = removed.OfferStreamStatus;
            return direction == MediaStreamStatusEnum.SendRecv || direction == MediaStreamStatusEnum.RecvOnly
                ? MediaStreamStatusEnum.RecvOnly
                : MediaStreamStatusEnum.Inactive;
        }

        /// <summary>
        /// Removes a remote media stream to this session.
        /// </summary>
        /// <param name="track">The remote track to remove.</param>
        private bool RemoveRemoteTrack(MediaStreamTrack track)
        {
            // TODO - CI - Do we need to do something else ? How to remove an Audio/Video Stream ?
            if (track == null)
            {
                return false;
            }

            if (track.Kind == SDPMediaTypesEnum.audio)
            {
                AudioStream audioStream = null;

                foreach (var checkAudioStream in AudioStreamList)
                {
                    if (checkAudioStream.RemoteTrack == track)
                    {
                        RequireRenegotiation = true;
                        checkAudioStream.RemoteTrack = null;
                        audioStream = checkAudioStream;
                        break;
                    }
                }

                if (audioStream != null)
                {
                    //if ( (audioStream.LocalTrack == null) && (audioStream.RemoteTrack == null) )
                    //{
                    //    AudioStreamList.Remove(audioStream);
                    //}
                    return true;
                }

            }
            else if (track.Kind == SDPMediaTypesEnum.video)
            {
                VideoStream videoStream = null;
                foreach (var checkVideoStream in VideoStreamList)
                {
                    if (checkVideoStream.RemoteTrack == track)
                    {
                        RequireRenegotiation = true;
                        checkVideoStream.RemoteTrack = null;
                        videoStream = checkVideoStream;
                        break;
                    }
                }

                if (videoStream != null)
                {
                    //if ( (videoStream.LocalTrack == null) && (videoStream.RemoteTrack == null) )
                    //{
                    //    VideoStreamList.Remove(videoStream);
                    //}
                    return true;
                }
            }
            else if (track.Kind == SDPMediaTypesEnum.text)
            {
                TextStream textStream = null;
                foreach (var checkTextStream in TextStreamList)
                {
                    if (checkTextStream.RemoteTrack == track)
                    {
                        RequireRenegotiation = true;
                        checkTextStream.RemoteTrack = null;
                        textStream = checkTextStream;
                        break;
                    }
                }

                if (textStream != null)
                {
                    //if ( (textStream.LocalTrack == null) && (textStream.RemoteTrack == null) )
                    //{
                    //    TextStreamList.Remove(textStream);
                    //}
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Adds a local media stream to this session. Local media tracks should be added by the
        /// application to control what session description offers and answers can be made as
        /// well as being used to match up with remote tracks.
        /// </summary>
        /// <param name="track">The local track to add.</param>
        private void AddLocalTrack(MediaStreamTrack track)
        {
            MediaStream currentMediaStream;
            if (track.Kind == SDPMediaTypesEnum.audio)
            {
                currentMediaStream = GetNextAudioStreamByLocalTrack();
            }
            else if (track.Kind == SDPMediaTypesEnum.video)
            {
                currentMediaStream = GetNextVideoStreamByLocalTrack();
            }
            else if (track.Kind == SDPMediaTypesEnum.text)
            {
                currentMediaStream = GetNextTextStreamByLocalTrack();
            }
            else
            {
                return;
            }

            // A stream a remote offer made, whose placeholder the track takes the place of (W3C addTrack takes a
            // transceiver that has no track and has never sent). It gets the destination and security context a
            // stream made for a track gets.
            bool takesPlaceholder = currentMediaStream.LocalTrack?.IsPlaceholder == true;
            if (takesPlaceholder)
            {
                InitIPEndPointAndSecurityContext(currentMediaStream);
            }

            if (track.StreamStatus == MediaStreamStatusEnum.Inactive)
            {
                // Inactive tracks don't use/require any local resources. Instead they are place holders
                // so that the session description offers/answers can be balanced with the remote party.
                // For example if the remote party offers audio and video but we only support audio we
                // can reject the call or we can accept the audio and answer with an inactive video
                // announcement.
                RequireRenegotiation = true;
                currentMediaStream.LocalTrack = track;
            }
            else
            {
                RequireRenegotiation = true;

                InitMediaStream(currentMediaStream);
                currentMediaStream.LocalTrack = track;
            }

            if (takesPlaceholder && IsRemoteOfferPending)
            {
                NegotiatePendingOffer(currentMediaStream);
            }
        }

        /// <summary>
        /// Whether a track the application adds can go on the stream: it has no local track, or only the
        /// placeholder setting a remote offer gave it, for an m-line that isn't declined or rejected, and that
        /// hasn't been set to send (W3C WebRTC addTrack reuses a transceiver of the track's kind that has no
        /// track and has never sent).
        /// </summary>
        private static bool IsFreeForLocalTrack(MediaStream stream)
        {
            var track = stream.LocalTrack;

            return track == null ||
                (track.IsPlaceholder && !stream.RejectedInAnswer && !IsSending(track.StreamStatus) &&
                 !(track.StreamStatusBeforeAnswer.HasValue && IsSending(track.StreamStatusBeforeAnswer.Value)));
        }

        private static bool IsSending(MediaStreamStatusEnum status) =>
            status == MediaStreamStatusEnum.SendRecv || status == MediaStreamStatusEnum.SendOnly;

        /// <summary>
        /// Negotiates the remote offer waiting for our answer again once a track of the application's has
        /// taken the place of a stream's placeholder, and installs what it agrees for that stream, as if the
        /// track had been added before the offer was set. The answer then has the offer's formats the track
        /// has, at the offer's payload types, in the direction both allow, or rejects the m-line if they have
        /// no format in common (RFC 3264 section 6, RFC 9429 section 5.3.1).
        /// </summary>
        /// <param name="stream">The stream the track was added to.</param>
        private void NegotiatePendingOffer(MediaStream stream)
        {
            var negotiation = SdpNegotiator.Negotiate(SdpType.offer, RemoteDescription, TakeNegotiationSnapshot());

            // The offer was taken when it was set, and the track changes only its own m-line. One the track can't
            // take is rejected; so is one that fails the whole offer now, which only the video FEC payload types
            // the track asks for can do.
            var media = negotiation.Succeeded ? negotiation.Media.FirstOrDefault(x => ReferenceEquals(x.Stream?.Stream, stream)) : null;
            if (media == null)
            {
                logger.LogWarning("The remote offer's {MediaType} m-line can't be taken with the track added ({Reason}), so the answer rejects it.", stream.MediaType, negotiation.FailureReason);

                stream.RejectedInAnswer = true;
                stream.LocalTrack.NarrowStreamStatusForAnswer(MediaStreamStatusEnum.Inactive);
                if (stream.MediaType == SDPMediaTypesEnum.video)
                {
                    stream.DisableUlpfec("The video stream is rejected.");
                }
                CloseRtcpSession(stream);
                return;
            }

            stream.RemoteTrack.Capabilities = media.RemoteFormats;
            stream.RemoteTrack.StreamStatus = media.RemoteStatus;
            stream.RejectedInAnswer = media.Rejected || media.Declined;

            bool accepted = ApplyStreamNegotiation(stream, media, RemoteDescription);

            _fecPayloadTypes.Adopt(negotiation.Fec);

            if (media.CloseRtcp)
            {
                CloseRtcpSession(stream);
            }

            if (accepted)
            {
                (stream as AudioStream)?.CheckAudioFormatsNegotiation();
                (stream as VideoStream)?.CheckVideoFormatsNegotiation();
                (stream as TextStream)?.CheckTextFormatsNegotiation();
            }
        }

        /// <summary>
        /// Adds a remote media stream to this session. Typically the only way remote tracks
        /// should get added is from setting the remote session description. Adding a remote
        /// track does not cause the creation of any local resources.
        /// </summary>
        /// <param name="track">The remote track to add.</param>
        private void AddRemoteTrack(MediaStreamTrack track)
        {
            MediaStream currentMediaStream;
            if (track.Kind == SDPMediaTypesEnum.audio)
            {
                currentMediaStream = GetNextAudioStreamByRemoteTrack();
            }
            else if (track.Kind == SDPMediaTypesEnum.video)
            {
                currentMediaStream = GetNextVideoStreamByRemoteTrack();
            }
            else if (track.Kind == SDPMediaTypesEnum.text)
            {
                currentMediaStream = GetNextTextStreamByRemoteTrack();
            }
            else
            {
                return;
            }

            RequireRenegotiation = true;
            currentMediaStream.RemoteTrack = track;

            // Even if there's no local audio/video track an RTCP session can still be required 
            // in case the remote party send reports (presumably in case we decide we do want
            // to send or receive audio on this session at some later stage).
            CreateRtcpSession(currentMediaStream);

        }

        protected void SetGlobalDestination(IPEndPoint rtpEndPoint, IPEndPoint rtcpEndPoint)
        {
            foreach (var audioStream in AudioStreamList)
            {
                audioStream.SetDestination(rtpEndPoint, rtcpEndPoint);
            }

            foreach (var videoStream in VideoStreamList)
            {
                videoStream.SetDestination(rtpEndPoint, rtcpEndPoint);
            }

            foreach (var textStream in TextStreamList)
            {
                textStream.SetDestination(rtpEndPoint, rtcpEndPoint);
            }
        }

        protected void SetGlobalSecurityContext(ProtectRtpPacket protectRtp, ProtectRtpPacket unprotectRtp, ProtectRtpPacket protectRtcp, ProtectRtpPacket unprotectRtcp)
        {
            foreach (var audioStream in AudioStreamList)
            {
                audioStream.SetSecurityContext(protectRtp, unprotectRtp, protectRtcp, unprotectRtcp);
            }

            foreach (var videoStream in VideoStreamList)
            {
                videoStream.SetSecurityContext(protectRtp, unprotectRtp, protectRtcp, unprotectRtcp);
            }

            foreach (var textStream in TextStreamList)
            {
                textStream.SetSecurityContext(protectRtp, unprotectRtp, protectRtcp, unprotectRtcp);
            }

            DrainPendingSecurePackets();
        }

        /// <summary>
        /// Stops the streams using their SRTP keys, whose DTLS association has ended, until
        /// <see cref="SetGlobalSecurityContext"/> sets the next one's.
        /// </summary>
        private protected void SuspendGlobalSecurityContext()
        {
            foreach (var stream in AudioStreamList.Concat<MediaStream>(VideoStreamList).Concat(TextStreamList))
            {
                stream.SuspendSecurityContext();
            }
        }

        private void InitIPEndPointAndSecurityContext(MediaStream mediaStream)
        {
            // Get primary AudioStream
            if ((m_primaryStream != null) && (mediaStream != null))
            {
                var secureContext = m_primaryStream.GetSecurityContext();
                if (secureContext != null)
                {
                    mediaStream.SetSecurityContext(secureContext.ProtectRtpPacket, secureContext.UnprotectRtpPacket, secureContext.ProtectRtcpPacket, secureContext.UnprotectRtcpPacket);
                }
                mediaStream.SetDestination(m_primaryStream.DestinationEndPoint, m_primaryStream.ControlDestinationEndPoint);
            }
        }

        protected virtual TextStream GetNextTextStreamByLocalTrack()
        {
            int index = TextStreamList.Count;
            if (index > 0)
            {
                foreach (var textStream in TextStreamList)
                {
                    if (IsFreeForLocalTrack(textStream))
                    {
                        return textStream;
                    }
                }
            }

            var newTextStream = GetOrCreateTextStream(index);
            newTextStream.AcceptRtpFromAny = AcceptRtpFromAny;

            if (index != 0)
            {
                InitIPEndPointAndSecurityContext(newTextStream);
            }

            return newTextStream;
        }

        private TextStream GetNextTextStreamByRemoteTrack()
        {
            int index = TextStreamList.Count;
            if (index > 0)
            {
                foreach (var textStream in TextStreamList)
                {
                    if (textStream.RemoteTrack == null)
                    {
                        return textStream;
                    }
                }
            }

            // We need to create new TextStream
            var newTextStream = GetOrCreateTextStream(index);
            newTextStream.AcceptRtpFromAny = AcceptRtpFromAny;

            // If it's not the first one we need to init it
            if (index != 0)
            {
                InitIPEndPointAndSecurityContext(newTextStream);
            }

            return newTextStream;
        }

        protected virtual AudioStream GetNextAudioStreamByLocalTrack()
        {
            int index = AudioStreamList.Count;
            if (index > 0)
            {
                foreach (var audioStream in AudioStreamList)
                {
                    if (IsFreeForLocalTrack(audioStream))
                    {
                        return audioStream;
                    }
                }
            }

            // We need to create new AudioStream
            var newAudioStream = GetOrCreateAudioStream(index);
            newAudioStream.AcceptRtpFromAny = AcceptRtpFromAny;

            // If it's not the first one we need to init it
            if (index != 0)
            {
                InitIPEndPointAndSecurityContext(newAudioStream);
            }

            return newAudioStream;
        }

        private AudioStream GetNextAudioStreamByRemoteTrack()
        {
            int index = AudioStreamList.Count;
            if (index > 0)
            {
                foreach (var audioStream in AudioStreamList)
                {
                    if (audioStream.RemoteTrack == null)
                    {
                        return audioStream;
                    }
                }
            }

            // We need to create new AudioStream
            var newAudioStream = GetOrCreateAudioStream(index);
            newAudioStream.AcceptRtpFromAny = AcceptRtpFromAny;

            // If it's not the first one we need to init it
            if (index != 0)
            {
                InitIPEndPointAndSecurityContext(newAudioStream);
            }

            return newAudioStream;
        }

        protected virtual VideoStream GetNextVideoStreamByLocalTrack()
        {
            int index = VideoStreamList.Count;
            if (index > 0)
            {
                foreach (var videoStream in VideoStreamList)
                {
                    if (IsFreeForLocalTrack(videoStream))
                    {
                        return videoStream;
                    }
                }
            }

            // We need to create new VideoStream and Init it
            var newVideoStream = GetOrCreateVideoStream(index);
            newVideoStream.AcceptRtpFromAny = AcceptRtpFromAny;

            InitIPEndPointAndSecurityContext(newVideoStream);
            return newVideoStream;
        }

        private VideoStream GetNextVideoStreamByRemoteTrack()
        {
            int index = VideoStreamList.Count;
            if (index > 0)
            {
                foreach (var videoStream in VideoStreamList)
                {
                    if (videoStream.RemoteTrack == null)
                    {
                        return videoStream;
                    }
                }
            }

            // We need to create new VideoStream and Init it
            var newVideoStream = GetOrCreateVideoStream(index);
            newVideoStream.AcceptRtpFromAny = AcceptRtpFromAny;

            InitIPEndPointAndSecurityContext(newVideoStream);
            return newVideoStream;
        }

        /// <summary>
        /// Attempts to get the first relay end point from any of the media streams. A media stream will have a relay end point
        /// set if is using TURN.
        /// </summary>
        private TurnRelayEndPoint GetFirstRelayEndPointFromMediaStreams()
        {
            return
                AudioStreamList.FirstOrDefault(x => x.IsUsingRelayEndPoint)?.RtpRelayEndPoint ??
                VideoStreamList.FirstOrDefault(x => x.IsUsingRelayEndPoint)?.RtpRelayEndPoint ??
                TextStreamList.FirstOrDefault(x => x.IsUsingRelayEndPoint)?.RtpRelayEndPoint;
        }

        /// <summary>
        /// Attempts to get the first RTP STUN server reflexive end point from any of the media streams. A media stream will only have a STUN reflexive end point
        /// set if a STUN client has been used to determine it.
        /// </summary>
        private IPEndPoint GetFirstRTPSrflxEndPointFromMediaStreams()
        {
            return
                AudioStreamList.Where(x => x.GetRTPChannel()?.RTPSrflxEndPoint != null).FirstOrDefault()?.GetRTPChannel()?.RTPSrflxEndPoint ??
                VideoStreamList.Where(x => x.GetRTPChannel()?.RTPSrflxEndPoint != null).FirstOrDefault()?.GetRTPChannel()?.RTPSrflxEndPoint ??
                TextStreamList.Where(x => x.GetRTPChannel()?.RTPSrflxEndPoint != null).FirstOrDefault()?.GetRTPChannel()?.RTPSrflxEndPoint;
        }

        /// <summary>
        /// Builds an offer or answer from the provided media streams (docs/sdp-negotiation-refactor.md,
        /// section 2.1), and keeps its SDP and the SDES keys it has with it, for when it's set.
        /// </summary>
        /// <param name="mode">Whether it's an offer or an answer.</param>
        /// <param name="buildStreams">The media streams, as the SDP has them.</param>
        /// <param name="created">The created offer or answer, to keep the SDP and keys with.</param>
        /// <param name="connectionAddress">Optional. If set this address will be used as
        /// the SDP Connection address. If not specified the Internet facing address will
        /// be used. IPAddress.Any and IPAddress. Any and IPv6Any are special cases. If they are set the respective
        /// Internet facing IPv4 or IPv6 address will be used.</param>
        /// <param name="offer">For an answer, the offer it answers. Each of its m= lines that none of the media
        /// streams is for is rejected in the answer.</param>
        private void BuildSessionDescription(SdpType mode, List<SdpBuildStream> buildStreams, CreatedDescription created,
            IPAddress connectionAddress, SDP offer = null)
        {
            var profile = new SipSdpProfile
            {
                ConnectionAddress = GetSdpLocalAddress(connectionAddress),
                UseSdpCryptoNegotiation = rtpSessionConfig.UseSdpCryptoNegotiation,
                UseSdpCryptoBestEffort = rtpSessionConfig.UseSdpCryptoBestEffort,
                SrtpCryptoSuites = SrtpCryptoSuites?.ToList() ?? new List<SDPSecurityDescription.CryptoSuites>(),
            };

            var input = SdpBuildInput.Take(m_sdpSessionID, RemoteDescription, buildStreams, null);

            var build = mode == SdpType.offer ?
                SdpBuilder.BuildOffer(input, profile, logger) :
                SdpBuilder.BuildAnswer(input, offer, profile, logger);

            created.LocalKeys = build.LocalKeys;

            SetSdpAnnouncementVersion(build.Sdp);

            created.Description = build.Sdp;
            created.Sdp = build.Sdp.ToString();
        }

        /// <summary>
        /// The port a stream's m-line has in our SDP when it's accepted: the multiplexed one, its own, or 0
        /// for a stream without an RTP channel, whose media type isn't supported.
        /// </summary>
        private int GetRtpPortForSessionDescription(MediaStream mediaStream)
        {
            if (rtpSessionConfig.IsMediaMultiplexed)
            {
                return m_primaryStream?.GetRtpPortForSessionDescription() ?? 0;
            }

            return mediaStream.HasRtpChannel() ? mediaStream.GetRtpPortForSessionDescription() : 0;
        }

        /// <summary>
        /// Sets up the SDES keys of ours an offer or answer has: for each stream, its SRTP handler takes
        /// any new keys, and once it has both sides' keys the stream gets its security context.
        /// </summary>
        private void InstallLocalKeys(List<SdpLocalKeys> localKeys)
        {
            foreach (var keys in localKeys)
            {
                var srtpHandler = keys.Stream.GetOrCreateSrtpHandler();

                if (keys.SecurityDescriptions != null)
                {
                    srtpHandler.SetupLocal(keys.SecurityDescriptions, keys.Type);
                }

                if (srtpHandler.IsNegotiationComplete)
                {
                    keys.Stream.SetSecurityContext(srtpHandler.ProtectRTP, srtpHandler.UnprotectRTP, srtpHandler.ProtectRTCP, srtpHandler.UnprotectRTCP);
                    DrainPendingSecurePackets();
                }
            }
        }

        /// <summary>
        /// The address for an SDP's c= line.
        /// </summary>
        /// <param name="connectionAddress">Optional. If set this address is used. If not, or if it's
        /// IPAddress.Any or IPv6Any: the bind address; else, from the first audio, video or text stream with a
        /// destination, that address if it's Any or IPv6Any (the far end has the stream inactive) or the local
        /// address the OS routes to it by; else the Internet facing address (IPv6 if IPv6Any was asked for and
        /// there's one).</param>
        private IPAddress GetSdpLocalAddress(IPAddress connectionAddress)
        {
            IPAddress localAddress = connectionAddress;

            if (localAddress == null || localAddress == IPAddress.Any || localAddress == IPAddress.IPv6Any)
            {
                if (rtpSessionConfig.BindAddress != null)
                {
                    localAddress = rtpSessionConfig.BindAddress;
                }
                else
                {
                    localAddress = null;
                    foreach (var audioStream in AudioStreamList)
                    {
                        if (audioStream.DestinationEndPoint != null && audioStream.DestinationEndPoint.Address != null)
                        {
                            if (IPAddress.Any.Equals(audioStream.DestinationEndPoint.Address) || IPAddress.IPv6Any.Equals(audioStream.DestinationEndPoint.Address))
                            {
                                // If the remote party has set an inactive media stream via the connection address then we do the same.
                                localAddress = audioStream.DestinationEndPoint.Address;
                                break;
                            }
                            else
                            {
                                localAddress = NetServices.GetLocalAddressForRemote(audioStream.DestinationEndPoint.Address);
                                break;
                            }
                        }
                    }

                    if (localAddress == null)
                    {
                        foreach (var videoStream in VideoStreamList)
                        {
                            if (videoStream.DestinationEndPoint != null && videoStream.DestinationEndPoint.Address != null)
                            {
                                if (IPAddress.Any.Equals(videoStream.DestinationEndPoint.Address) || IPAddress.IPv6Any.Equals(videoStream.DestinationEndPoint.Address))
                                {
                                    // If the remote party has set an inactive media stream via the connection address then we do the same.
                                    localAddress = videoStream.DestinationEndPoint.Address;
                                    break;
                                }
                                else
                                {
                                    localAddress = NetServices.GetLocalAddressForRemote(videoStream.DestinationEndPoint.Address);
                                    break;
                                }
                            }
                        }
                    }

                    if (localAddress == null)
                    {
                        foreach (var textStream in TextStreamList)
                        {
                            if (textStream.DestinationEndPoint != null && textStream.DestinationEndPoint.Address != null)
                            {
                                if (IPAddress.Any.Equals(textStream.DestinationEndPoint.Address) || IPAddress.IPv6Any.Equals(textStream.DestinationEndPoint.Address))
                                {
                                    // If the remote party has set an inactive media stream via the connection address then we do the same.
                                    localAddress = textStream.DestinationEndPoint.Address;
                                    break;
                                }
                                else
                                {
                                    localAddress = NetServices.GetLocalAddressForRemote(textStream.DestinationEndPoint.Address);
                                    break;
                                }
                            }
                        }
                    }

                    if (localAddress == null)
                    {
                        if (connectionAddress == IPAddress.IPv6Any && NetServices.InternetDefaultIPv6Address != null)
                        {
                            // If an IPv6 address has been requested AND there is a public IPv6 address available use it.
                            localAddress = NetServices.InternetDefaultIPv6Address;
                        }
                        else
                        {
                            localAddress = NetServices.InternetDefaultAddress;
                        }
                    }
                }
            }

            return localAddress;
        }

        /// <summary>
        /// Creates a new RTP channel (which manages the UDP socket sending and receiving RTP
        /// packets) for use with this session.
        /// </summary>
        /// <returns>A new RTPChannel instance.</returns>
        protected virtual RTPChannel CreateRtpChannel()
        {
            if (rtpSessionConfig.IsMediaMultiplexed)
            {
                if (MultiplexRtpChannel != null)
                {
                    return MultiplexRtpChannel;
                }
            }

            // If RTCP is multiplexed we don't need a control socket.
            int bindPort = (rtpSessionConfig.BindPort == 0) ? 0 : rtpSessionConfig.BindPort + m_rtpChannelsCount;
            var rtpChannel = new RTPChannel(!rtpSessionConfig.IsRtcpMultiplexed, rtpSessionConfig.BindAddress, bindPort, rtpSessionConfig.RtpPortRange);


            if (rtpSessionConfig.IsMediaMultiplexed)
            {
                MultiplexRtpChannel = rtpChannel;
            }

            rtpChannel.OnRTPDataReceived += OnReceive;
            rtpChannel.OnControlDataReceived += OnReceive; // RTCP packets could come on RTP or control socket.
            rtpChannel.OnClosed += OnRTPChannelClosed;

            // Start the RTP, and if required the Control, socket receivers and the RTCP session.
            rtpChannel.Start();

            m_rtpChannelsCount++;

            return rtpChannel;
        }

        /// <summary>
        /// Takes a read-only copy of what the offers and answers so far have agreed for the session's media
        /// streams, and how they stand now: directions, formats, the sending format, header extensions,
        /// SSRCs, destinations and security, and for a peer connection its signalling and data channels.
        /// For diagnostics, such as the SDP inspector; taking one changes nothing.
        /// </summary>
        /// <returns>The snapshot. It holds only values, so it doesn't change after it's taken.</returns>
        [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
        public MediaSessionSnapshot GetMediaSnapshot()
            => MediaSessionSnapshotBuilder.Build(this, rtpSessionConfig.RtpSecureMediaOption);

        /// <summary>
        /// Gets the media streams available in this session. Will only be audio, video or both.
        /// media streams represent an audio or video source that we are sending to the remote party.
        /// </summary>
        /// <returns>A list of the local tracks that have been added to this session.</returns>
        protected List<MediaStream> GetMediaStreams()
        {
            var mediaStreams = GetMediaStreamsForSdp();

            foreach (var (stream, track) in mediaStreams)
            {
                stream.LocalTrack ??= track;
            }

            return mediaStreams.Select(x => x.Stream).ToList();
        }

        /// <summary>
        /// The streams an offer or answer has, each with the local track it has in the SDP, without changing
        /// any stream. A stream with only a remote track, whose RTCP is still running, goes in with a new
        /// track that isn't the stream's: setting the description makes it the stream's, as
        /// <see cref="GetMediaStreams"/> does at once. It's inactive, or for a stream whose local track the
        /// application removed, in the direction the stream kept (<see cref="GetStatusWithoutLocalTrack"/>).
        /// </summary>
        private protected List<(MediaStream Stream, MediaStreamTrack Track)> GetMediaStreamsForSdp()
        {
            var mediaStreams = new List<(MediaStream Stream, MediaStreamTrack Track)>();

            foreach (var stream in AudioStreamList
                .Concat<MediaStream>(VideoStreamList)
                .Concat(TextStreamList))
            {
                if (stream.LocalTrack != null)
                {
                    mediaStreams.Add((stream, stream.LocalTrack));
                }
                else if (stream.RtcpSession != null && !stream.RtcpSession.IsClosed && stream.RemoteTrack != null)
                {
                    // Its own copy of the remote formats, with what the stream adds to a local track it's given,
                    // so the SDP has the formats the track will have.
                    var standInTrack = new MediaStreamTrack(stream.MediaType, false, stream.RemoteTrack.Capabilities?.ToList(), stream.StatusWithoutLocalTrack);
                    if (stream.MediaType == SDPMediaTypesEnum.audio)
                    {
                        MediaStream.AddDefaultRTPEventFormat(standInTrack);
                    }
                    mediaStreams.Add((stream, standInTrack));
                }
            }

            mediaStreams.Sort((a, b) => a.Stream.MediaInsertionOrder.CompareTo(b.Stream.MediaInsertionOrder));
            return mediaStreams;
        }

        /// <summary>
        /// Determines whether a media stream is part of the negotiated session and should have
        /// its RTCP session started. A stream that is not negotiated will never receive any media,
        /// so starting its RTCP session would only result in its inactivity timer firing a
        /// spurious timeout (which for a SIP call results in the call being hung up).
        /// </summary>
        /// <remarks>
        /// If no remote description has been set the session is being used without SDP negotiation
        /// (e.g. with a manually set destination) and the stream is treated as ready.
        /// </remarks>
        /// <param name="stream">The media stream to check.</param>
        /// <returns>True if the stream's RTCP session should be started.</returns>
        private bool IsStreamReadyToStart(MediaStream stream)
        {
            if (stream.RtcpSession == null || stream.RtcpSession.IsClosed)
            {
                return false;
            }

            if (stream.LocalTrack == null || stream.LocalTrack.StreamStatus == MediaStreamStatusEnum.Inactive)
            {
                // The local track may have been disabled if there were no matching capabilities with
                // the remote party, or the remote party rejected the stream with a port of 0.
                return false;
            }

            if (RemoteDescription != null &&
                (stream.RemoteTrack == null || stream.RemoteTrack.StreamStatus == MediaStreamStatusEnum.Inactive))
            {
                // The remote description has no media announcement for this stream, e.g. an audio and
                // video session answering an audio only offer.
                return false;
            }

            return true;
        }

        /// <summary>
        /// Starts the RTCP session(s) that monitor this RTP session.
        /// </summary>
        public virtual Task Start()
        {
            if (!IsAudioStarted)
            {
                foreach (var audioStream in AudioStreamList)
                {
                    if (audioStream.HasAudio && IsStreamReadyToStart(audioStream))
                    {
                        // The local audio track may have been disabled if there were no matching capabilities with
                        // the remote party.
                        audioStream.RtcpSession.Start();
                        IsAudioStarted = true;
                    }
                }
            }

            if (!IsVideoStarted)
            {
                foreach (var videoStream in VideoStreamList)
                {
                    if (videoStream.HasVideo && IsStreamReadyToStart(videoStream))
                    {
                        // The local video track may have been disabled if there were no matching capabilities with
                        // the remote party.
                        videoStream.RtcpSession.Start();
                        IsVideoStarted = true;
                    }
                }
            }

            if (!IsTextStarted)
            {
                foreach (var textStream in TextStreamList)
                {
                    if (textStream.HasText && IsStreamReadyToStart(textStream))
                    {
                        // The local video track may have been disabled if there were no matching capabilities with
                        // the remote party.
                        textStream.RtcpSession.Start();
                        IsTextStarted = true;
                    }
                }
            }

            OnStarted?.Invoke();
            return Task.CompletedTask;
        }

        /// <summary>
        /// Sends an audio sample to the remote peer. (on the primary one)
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the audio sample. This
        /// value is added to the previous RTP timestamp when building the RTP header. After a pause in
        /// sending, the timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        public void SendAudio(uint durationRtpUnits, byte[] sample)
        {
            //logger.LogTrace("SendAudio: durationRtpUnits={DurationRtpUnits}, sample size={Sample}", durationRtpUnits, sample?.Length);

            AudioStream?.SendAudio(durationRtpUnits, sample);
        }

        /// <summary>
        /// Sends a video sample to the remote peer. (on the primary one)
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the video sample. This
        /// value is added to the previous RTP timestamp when building the RTP header. After a pause in
        /// sending, the timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="sample">The video sample to set as the RTP packet payload.</param>
        public void SendVideo(uint durationRtpUnits, byte[] sample)
        {
            VideoStream?.SendVideo(durationRtpUnits, sample);
        }

        /// <summary>
        /// Sends a video sample to the remote peer (on the primary stream), reading it from a span rather than an
        /// array, for example a frame an encoder has written into a re-used buffer.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the video sample. This
        /// value is added to the previous RTP timestamp when building the RTP header. After a pause in
        /// sending, the timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="sample">The encoded video frame. It is only read during the call, so its memory can be
        /// re-used as soon as this returns.</param>
        /// <remarks>Sends exactly the packets <see cref="SendVideo(uint, byte[])"/> sends for the same frame.</remarks>
        public void SendVideo(uint durationRtpUnits, ReadOnlySpan<byte> sample)
        {
            VideoStream?.SendVideo(durationRtpUnits, sample);
        }

        /// <summary>
        /// Sends an audio sample to the remote peer (on the primary stream), with the time it was captured.
        /// See <see cref="AudioStream.SendAudio(uint, byte[], long)"/>.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the audio sample.</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        /// <param name="captureTimestamp">When the sample's first audio sample was captured, from
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.</param>
        public void SendAudio(uint durationRtpUnits, byte[] sample, long captureTimestamp)
        {
            AudioStream?.SendAudio(durationRtpUnits, sample, captureTimestamp);
        }

        /// <summary>
        /// Sends a video sample to the remote peer (on the primary stream), with the time it was captured.
        /// See <see cref="VideoStream.SendVideo(uint, byte[], long)"/>.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the video sample.</param>
        /// <param name="sample">The video sample to set as the RTP packet payload.</param>
        /// <param name="captureTimestamp">When the frame was captured, from
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>, before it was encoded.</param>
        public void SendVideo(uint durationRtpUnits, byte[] sample, long captureTimestamp)
        {
            VideoStream?.SendVideo(durationRtpUnits, sample, captureTimestamp);
        }

        /// <summary>
        /// Sends a video sample to the remote peer (on the primary stream), with the time it was captured, reading it
        /// from a span rather than an array. See <see cref="VideoStream.SendVideo(uint, ReadOnlySpan{byte}, long)"/>.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the video sample.</param>
        /// <param name="sample">The encoded video frame. It is only read during the call.</param>
        /// <param name="captureTimestamp">When the frame was captured, from
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>, before it was encoded.</param>
        public void SendVideo(uint durationRtpUnits, ReadOnlySpan<byte> sample, long captureTimestamp)
        {
            VideoStream?.SendVideo(durationRtpUnits, sample, captureTimestamp);
        }

        /// <summary>
        /// Sends an audio sample to the remote peer (on the primary stream) with an explicit RTP timestamp.
        /// Use this instead of <see cref="SendAudio(uint, byte[])"/> when the presentation time of each sample
        /// is known (e.g. live or relayed sources).
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp of the sample's first audio sample, in the sending
        /// format's clock rate.</param>
        /// <param name="durationRtpUnits">The length of this sample in RTP timestamp units (its sample count),
        /// not the gap to the next sample.</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        public void SendAudioAt(uint rtpTimestamp, uint durationRtpUnits, byte[] sample)
        {
            AudioStream?.SendAudioAt(rtpTimestamp, durationRtpUnits, sample);
        }

        /// <summary>
        /// Sends a video sample to the remote peer (on the primary stream) with an explicit RTP timestamp.
        /// Every RTP packet of the sample carries <paramref name="rtpTimestamp"/>. Use this instead of
        /// <see cref="SendVideo(uint, byte[])"/> when the presentation time of each frame is known but the
        /// time until the next frame is not (e.g. live or relayed sources).
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp for the sample, in the sending format's clock rate.</param>
        /// <param name="sample">The video sample to set as the RTP packet payload.</param>
        public void SendVideoAt(uint rtpTimestamp, byte[] sample)
        {
            VideoStream?.SendVideoAt(rtpTimestamp, sample);
        }

        /// <summary>
        /// Sends a video sample to the remote peer (on the primary stream) with an explicit RTP timestamp, reading it
        /// from a span rather than an array. Every RTP packet of the sample carries <paramref name="rtpTimestamp"/>.
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp for the sample, in the sending format's clock rate.</param>
        /// <param name="sample">The encoded video frame. It is only read during the call.</param>
        /// <remarks>Sends exactly the packets <see cref="SendVideoAt(uint, byte[])"/> sends for the same frame.</remarks>
        public void SendVideoAt(uint rtpTimestamp, ReadOnlySpan<byte> sample)
        {
            VideoStream?.SendVideoAt(rtpTimestamp, sample);
        }

        /// <summary>
        /// Sends a text sample to the remote peer. (on the primary one)
        /// </summary>
        /// <param name="sample">The text sample to set as the RTP packet payload.</param>
        public void SendText(byte[] sample)
        {
            TextStream?.SendText(sample);
        }

        /// <summary>
        /// Sends a DTMF tone as an RTP event to the remote party. (on the primary one)
        /// </summary>
        /// <param name="key">The DTMF tone to send.</param>
        /// <param name="ct">RTP events can span multiple RTP packets. This token can
        /// be used to cancel the send.</param>
        public virtual Task SendDtmf(byte key, CancellationToken ct)
        {
            return AudioStream?.SendDtmf(key, ct);
        }

        public Task SendDtmfEvent(RTPEvent rtpEvent, CancellationToken cancellationToken, int clockRate = RTPSession.DEFAULT_AUDIO_CLOCK_RATE, int samplePeriod = RTPSession.RTP_EVENT_DEFAULT_SAMPLE_PERIOD_MS)
        {
            return AudioStream?.SendDtmfEvent(rtpEvent, cancellationToken, clockRate, samplePeriod);
        }

        /// <summary>
        /// Close the session and RTP channel.
        /// </summary>
        public virtual void Close(string reason)
        {
            if (!IsClosed)
            {
                IsClosed = true;

                foreach (var audioStream in AudioStreamList)
                {
                    if (audioStream != null)
                    {
                        CloseMediaStream(reason, audioStream);
                    }
                }

                foreach (var videoStream in VideoStreamList)
                {
                    if (videoStream != null)
                    {
                        CloseMediaStream(reason, videoStream);
                    }
                }

                foreach (var textStream in TextStreamList)
                {
                    if (textStream != null)
                    {
                        CloseMediaStream(reason, textStream);
                    }
                }

                ClearPendingSecurePackets();

                OnRtpClosed?.Invoke(reason);
                OnClosed?.Invoke();
            }
        }

        private void CloseMediaStream(string reason, MediaStream mediaStream)
        {
            mediaStream.IsClosed = true;
            CloseRtcpSession(mediaStream, reason);

            if (mediaStream.HasRtpChannel())
            {
                var rtpChannel = mediaStream.GetRTPChannel();
                rtpChannel.OnRTPDataReceived -= OnReceive;
                rtpChannel.OnControlDataReceived -= OnReceive;
                rtpChannel.OnClosed -= OnRTPChannelClosed;
                rtpChannel.Close(reason);
            }
        }

        private readonly IPEndPointMap<IPEndPoint> m_mapToIPv4 = IPEndPointMap.ToIPv4();

        protected void OnReceive(int localPort, IPEndPoint remoteEndPoint, byte[] buffer)
        {
            //logger.LogDebug("RTP Session OnReceive from {RemoteEndPoint} {length} bytes buffer[0]={zeroByte}.", remoteEndPoint, buffer.Length, buffer[0]);

            if (remoteEndPoint.Address.IsIPv4MappedToIPv6)
            {
                // Required for matching existing RTP end points (typically set from SDP) and
                // whether or not the destination end point should be switched. The end point
                // received is left as it is, the receiver passes it on again for the next packet.
                remoteEndPoint = m_mapToIPv4.Map(remoteEndPoint);
            }

            // Quick sanity check on whether this is not an RTP or RTCP packet.
            if (IsPlausibleRtpOrRtcpPacket(buffer))
            {
                if (IsAwaitingSecureContext())
                {
                    // The remote peer starts sending as soon as its own handshake completes which can
                    // precede this end finishing its SRTP set up. Hold the packet rather than dropping
                    // it, otherwise the opening key frame is very often lost, and the stream waits for
                    // a key frame request to recover, or never does if none is agreed.
                    BufferPacketUntilSecureContextReady(localPort, remoteEndPoint, buffer);
                }
                else if (m_hasPendingSecurePackets && QueueBehindPendingSecurePackets(localPort, remoteEndPoint, buffer))
                {
                    // Anything held while the secure context was coming up must be delivered first so the
                    // stream is presented to the depacketisers in arrival order. This packet is queued behind
                    // it, and delivered with it by whichever thread is delivering them.
                    DrainPendingSecurePackets();
                }
                else
                {
                    DispatchReceivedPacket(localPort, remoteEndPoint, buffer, DateTime.Now, TransportWideCC.Now);
                }
            }
        }

        /// <summary>
        /// Checks the version bits and minimum length of a received packet. RTCP packets can be
        /// as short as 8 bytes (an empty receiver report) or 12 bytes (a reduced-size standalone
        /// PLI, RFC 5506), so they can't be held to the 12 byte RTP header minimum.
        /// </summary>
        private static bool IsPlausibleRtpOrRtcpPacket(byte[] buffer)
        {
            if (buffer == null || buffer.Length < RTCPHeader.HEADER_BYTES_LENGTH + 4 || buffer[0] < 128 || buffer[0] > 191)
            {
                return false;
            }

            if (RTCPReportTypes.IsDefined(buffer[1]))
            {
                // RTCP header plus the sender SSRC.
                return true;
            }

            return buffer.Length > RTPHeader.MIN_HEADER_LEN;
        }

        /// <summary>
        /// Delivers a received packet to its stream.
        /// </summary>
        /// <param name="receivedAt">When the packet was received, which for one that was held is before now.</param>
        /// <param name="arrival">The same time on <see cref="TransportWideCC.Now"/>.</param>
        private void DispatchReceivedPacket(int localPort, IPEndPoint remoteEndPoint, byte[] buffer, DateTime receivedAt, TimeSpan arrival)
        {
            if (RTCPReportTypes.IsDefined(buffer[1]))
            {
                // Only call OnReceiveRTCPPacket for supported RTCPCompoundPacket types
                if (buffer[1] == (byte)RTCPReportTypesEnum.SR ||
                    buffer[1] == (byte)RTCPReportTypesEnum.RR ||
                    buffer[1] == (byte)RTCPReportTypesEnum.SDES ||
                    buffer[1] == (byte)RTCPReportTypesEnum.BYE ||
                    buffer[1] == (byte)RTCPReportTypesEnum.PSFB ||
                    buffer[1] == (byte)RTCPReportTypesEnum.RTPFB)
                {
                    OnReceiveRTCPPacket(localPort, remoteEndPoint, buffer);
                }
            }
            else
            {
                OnReceiveRTPPacket(localPort, remoteEndPoint, buffer, receivedAt, arrival);
            }
        }

        /// <summary>
        /// Holds an RTP or RTCP packet that arrived before the secure context was ready. The
        /// queue is bounded on both count and age so a peer that never completes its handshake
        /// cannot grow it. The oldest packets are discarded on overflow.
        /// </summary>
        private void BufferPacketUntilSecureContextReady(int localPort, IPEndPoint remoteEndPoint, byte[] buffer)
        {
            int discardedAged = 0;
            int discardedOverflow = 0;
            int pendingCount;

            lock (m_pendingSecurePacketsLock)
            {
                if (IsClosed)
                {
                    return;
                }

                var now = DateTime.Now;

                while (m_pendingSecurePackets.Count > 0 &&
                    now.Subtract(m_pendingSecurePackets.Peek().ReceivedAt).TotalMilliseconds > PENDING_SECURE_PACKETS_MAX_AGE_MS)
                {
                    m_pendingSecurePackets.Dequeue();
                    discardedAged++;
                }

                while (m_pendingSecurePackets.Count >= PENDING_SECURE_PACKETS_MAX_COUNT)
                {
                    m_pendingSecurePackets.Dequeue();
                    discardedOverflow++;
                }

                m_pendingSecurePackets.Enqueue(new PendingSecurePacket
                {
                    LocalPort = localPort,
                    RemoteEndPoint = remoteEndPoint,
                    Buffer = buffer,
                    ReceivedAt = now,
                    Arrival = TransportWideCC.Now
                });

                m_hasPendingSecurePackets = true;
                pendingCount = m_pendingSecurePackets.Count;
            }

            if (discardedAged > 0 || discardedOverflow > 0)
            {
                logger.LogWarning("RTP or RTCP packets received before secure context ready were discarded, {DiscardedAged} older than {MaxAgeMilliseconds}ms and {DiscardedOverflow} over the {MaxCount} packet limit.",
                    discardedAged, PENDING_SECURE_PACKETS_MAX_AGE_MS, discardedOverflow, PENDING_SECURE_PACKETS_MAX_COUNT);
            }
            else
            {
                logger.LogDebug("RTP or RTCP packet received before secure context ready, buffered, {PendingCount} packet(s) pending.", pendingCount);
            }
        }

        /// <summary>
        /// Queues a packet received once the secure context is ready behind any still held from before it
        /// was, or still being delivered.
        /// </summary>
        /// <returns>True if it was queued, false if nothing is held, so it can be delivered at once.</returns>
        private bool QueueBehindPendingSecurePackets(int localPort, IPEndPoint remoteEndPoint, byte[] buffer)
        {
            lock (m_pendingSecurePacketsLock)
            {
                if (m_pendingSecurePackets.Count == 0 && !m_drainingPendingSecurePackets)
                {
                    return false;
                }

                m_pendingSecurePackets.Enqueue(new PendingSecurePacket
                {
                    LocalPort = localPort,
                    RemoteEndPoint = remoteEndPoint,
                    Buffer = buffer,
                    ReceivedAt = DateTime.Now,
                    Arrival = TransportWideCC.Now
                });
                m_hasPendingSecurePackets = true;
                return true;
            }
        }

        /// <summary>
        /// Delivers any packets that were held while the secure context was being set up, in the order they
        /// arrived, along with any received while they're delivered. Safe to call at any point, from any
        /// thread: it is a no-op when nothing is pending, and while another thread is delivering them.
        /// </summary>
        /// <remarks>
        /// A packet that fails is logged and the rest are still delivered, as on the receive path: nothing the
        /// remote party sends, nor an exception from an application's handler, makes setting the description
        /// that readied the secure context fail.
        /// </remarks>
        protected void DrainPendingSecurePackets()
        {
            if (!m_hasPendingSecurePackets)
            {
                return;
            }

            if (IsAwaitingSecureContext())
            {
                return;
            }

            lock (m_pendingSecurePacketsLock)
            {
                if (m_drainingPendingSecurePackets)
                {
                    // Another thread is delivering them, and delivers any queued behind them too.
                    return;
                }

                m_drainingPendingSecurePackets = true;
            }

            int delivered = 0;

            while (true)
            {
                PendingSecurePacket packet;

                lock (m_pendingSecurePacketsLock)
                {
                    if (m_pendingSecurePackets.Count == 0 || IsClosed)
                    {
                        m_pendingSecurePackets.Clear();
                        m_hasPendingSecurePackets = false;
                        m_drainingPendingSecurePackets = false;
                        break;
                    }

                    packet = m_pendingSecurePackets.Dequeue();
                }

                if (delivered++ == 0)
                {
                    logger.LogDebug("Secure context ready, delivering the RTP or RTCP packet(s) buffered for it.");
                }

                try
                {
                    DispatchReceivedPacket(packet.LocalPort, packet.RemoteEndPoint, packet.Buffer, packet.ReceivedAt, packet.Arrival);
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception delivering an RTP or RTCP packet buffered for the secure context. {ErrorMessage}", excp.Message);
                }
            }
        }

        /// <summary>
        /// Discards any packets held waiting for the secure context.
        /// </summary>
        private void ClearPendingSecurePackets()
        {
            lock (m_pendingSecurePacketsLock)
            {
                m_pendingSecurePackets.Clear();
                m_hasPendingSecurePackets = false;
            }
        }

        private void OnReceiveRTCPPacket(int localPort, IPEndPoint remoteEndPoint, byte[] buffer)
        {
            //logger.LogTrace("RTCP packet received from {RemoteEndPoint} {Buffer}", remoteEndPoint, buffer.HexStr());

            #region RTCP packet.

            // Get the SSRC in order to be able to figure out which media type 
            // This will let us choose the apropriate unprotect methods

            uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4));


            MediaStream mediaStream = GetMediaStream(ssrc);
            var secureContext = mediaStream?.GetSecurityContext() ?? PrimaryStream?.GetSecurityContext();

            if (secureContext != null)
            {
                int res = secureContext.UnprotectRtcpPacket(buffer, buffer.Length, out int outBufLen);
                if (res != 0)
                {
                    (mediaStream ?? PrimaryStream)?.SrtcpErrors.Record(res);
                    logger.LogWarning("SRTCP unprotect failed for {MediaType} track, result {Result}.", PrimaryStream.MediaType, res);
                    return;
                }
                else
                {
                    buffer = buffer.AsSpan(0, outBufLen).ToArray();
                }
            }

            var rtcpPkt = new RTCPCompoundPacket(buffer);
            if (rtcpPkt != null)
            {
                mediaStream = GetMediaStream(rtcpPkt);

                if (!IsClosed)
                {
                    foreach (var receptionReport in (rtcpPkt.SenderReport?.ReceptionReports ?? []).Concat(rtcpPkt.ReceiverReport?.ReceptionReports ?? []))
                    {
                        var reportedStream = GetMediaStream(receptionReport.SSRC);
                        reportedStream?.RtcpSession?.UpdateRoundTripTime(receptionReport);
                        reportedStream?.OnReceptionReport(receptionReport.SSRC);
                    }

                    foreach (var feedback in rtcpPkt.FeedbackMessages)
                    {
                        if (feedback.Header.PacketType == RTCPReportTypesEnum.RTPFB &&
                            feedback.Header.FeedbackMessageType == RTCPFeedbackTypesEnum.NACK &&
                            GetMediaStream(feedback.MediaSSRC) is { LocalTrack: { } localTrack } nackedStream &&
                            localTrack.Ssrc == feedback.MediaSSRC)
                        {
                            nackedStream.ResendLostPackets(feedback);
                        }
                        else if (feedback.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                            feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI &&
                            GetMediaStream(feedback.MediaSSRC) is { } pliStream)
                        {
                            pliStream.KeyFrameRequestReceived(feedback);
                        }
                        else if (feedback.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                            feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR &&
                            feedback.FeedbackSSRCs != null)
                        {
                            // A Full Intra Request names the streams it's for in its FCI (RFC 5104 section 4.3.1).
                            foreach (var firStream in feedback.FeedbackSSRCs.Where(target => target != 0).Select(GetMediaStream).Where(stream => stream != null).Distinct())
                            {
                                firStream.KeyFrameRequestReceived(feedback);
                            }
                        }
                    }
                }

                if (rtcpPkt.Bye != null)
                {
                    logger.LogDebug("RTCP BYE received for SSRC {SSRC}, reason {Reason}.", rtcpPkt.Bye.SSRC, rtcpPkt.Bye.Reason);

                    // In some cases, such as a SIP re-INVITE, it's possible the RTP session
                    // will keep going with a new remote SSRC. 
                    if (mediaStream?.RemoteTrack != null && rtcpPkt.Bye.SSRC == mediaStream.RemoteTrack.Ssrc)
                    {
                        mediaStream.RtcpSession?.RemoveReceptionReport(rtcpPkt.Bye.SSRC);
                        //AudioDestinationEndPoint = null;
                        //AudioControlDestinationEndPoint = null;
                        mediaStream.RemoteTrack.Ssrc = 0;
                        mediaStream.ResetFecReceiveState();
                    }
                    else
                    {
                        // We close peer connection only if there is no more local/remote tracks on the primary stream
                        if ((m_primaryStream?.RemoteTrack == null) && (m_primaryStream?.LocalTrack == null))
                        {
                            OnRtcpBye?.Invoke(rtcpPkt.Bye.Reason);
                        }
                    }
                }
                else if (!IsClosed)
                {
                    // Read once: a Close on another thread can null the stream's RTCP session at any
                    // point in this block, the IsClosed check above only narrows that window.
                    var rtcpSession = mediaStream?.RtcpSession;

                    if (rtcpSession != null)
                    {
                        if (rtcpSession.LastActivityAt == DateTime.MinValue)
                        {
                            // On the first received RTCP report for a session check whether the remote end point matches the
                            // expected remote end point. If not it's "likely" that a private IP address was specified in the SDP.
                            // Take the risk and switch the remote control end point to the one we are receiving from.
                            if ((mediaStream.ControlDestinationEndPoint == null ||
                                !mediaStream.ControlDestinationEndPoint.Address.Equals(remoteEndPoint.Address) ||
                                mediaStream.ControlDestinationEndPoint.Port != remoteEndPoint.Port))
                            {
                                logger.LogDebug("{MediaType} control end point switched from {ControlDestinationEndPoint} to {RemoteEndPoint}.", mediaStream.MediaType, mediaStream.ControlDestinationEndPoint, remoteEndPoint);
                                mediaStream.ControlDestinationEndPoint = remoteEndPoint;
                            }
                        }

                        rtcpSession.ReportReceived(remoteEndPoint, rtcpPkt);
                        mediaStream.RaiseOnReceiveReportByIndex(remoteEndPoint, rtcpPkt);
                    }
                    else if (rtcpPkt.ReceiverReport?.SSRC == RTCP_RR_NOSTREAM_SSRC)
                    {
                        // Ignore for the time being. Not sure what use an empty RTCP Receiver Report can provide.
                    }
                    else if (AudioStream?.RtcpSession?.PacketsReceivedCount > 0 || VideoStream?.RtcpSession?.PacketsReceivedCount > 0 || TextStream?.RtcpSession?.PacketsReceivedCount > 0)
                    {
                        // Only give this warning if we've received at least one RTP packet.
                        //logger.LogWarning("Could not match an RTCP packet against any SSRC's in the session.");
                        //logger.LogTrace(rtcpPkt.GetDebugSummary());
                    }
                }
            }
            else
            {
                logger.LogWarning("Failed to parse RTCP compound report.");
            }

            #endregion
        }

        private void OnReceiveRTPPacket(int localPort, IPEndPoint remoteEndPoint, byte[] buffer, DateTime receivedAt, TimeSpan arrival)
        {
            //logger.LogDebug("RTPSession OnReceiveRTPPacket received from {RemoteEndPoint} {length} bytes.", remoteEndPoint, buffer.Length);

            if (!IsClosed)
            {
                var hdr = new RTPHeader(buffer);

                MediaStream mediaStream = GetMediaStream(hdr.SyncSource);

                if (mediaStream == null)
                {
                    // RFC 9143 Section 9.2: a stream whose MID matches no m= section isn't decoded.
                    mediaStream = GetMediaStreamFromMid(hdr, out string mid);
                    if (mediaStream == null && mid != null)
                    {
                        logger.LogDebug("An RTP packet with SSRC {SyncSource} has MID {Mid}, which doesn't match an m= section. Packet discarded.", hdr.SyncSource, mid);
                        return;
                    }
                }

                if ((mediaStream == null) && (AudioStreamList.Count < 2) && (VideoStreamList.Count < 2) && (TextStreamList.Count < 2))
                {
                    mediaStream = GetMediaStreamFromPayloadType(hdr.PayloadType);
                }

                if (mediaStream == null)
                {
                    mediaStream = GetMediaStreamByRTPPort(localPort);
                }

                if (mediaStream == null)
                {
                    logger.LogWarning("An RTP packet with SSRC {SyncSource} and payload ID {PayloadType} was received that could not be matched to an audio or video stream.", hdr.SyncSource, hdr.PayloadType);
                    return;
                }

                hdr.ReceivedTime = receivedAt;
                mediaStream.OnReceiveRTPPacket(hdr, localPort, remoteEndPoint, buffer, arrival);
            }
        }

        /// <summary>
        /// Gets the media stream whose m= section has the MID in an RTP packet's MID header extension
        /// (RFC 9143 Section 15.2). Only m= sections whose remote description has the extension are matched.
        /// </summary>
        /// <param name="hdr">The header of the received RTP packet.</param>
        /// <param name="mid">The MID in the packet, or null if it has none.</param>
        /// <returns>The media stream for the MID, or null if the packet has no MID or no m= section has it.</returns>
        private MediaStream GetMediaStreamFromMid(RTPHeader hdr, out string mid)
        {
            mid = null;

            if (hdr.HeaderExtensionFlag != 1 || hdr.ExtensionPayload == null)
            {
                return null;
            }

            List<RTPHeaderExtensionData> extensions = null;

            return FindMediaStreamForMid(AudioStreamList, hdr, ref extensions, ref mid) ??
                FindMediaStreamForMid(VideoStreamList, hdr, ref extensions, ref mid);
        }

        private static MediaStream FindMediaStreamForMid<T>(List<T> mediaStreams, RTPHeader hdr,
            ref List<RTPHeaderExtensionData> extensions, ref string mid) where T : MediaStream
        {
            foreach (var mediaStream in mediaStreams)
            {
                int midId = mediaStream.RemoteMidHeaderExtensionId;
                if (midId == 0)
                {
                    continue;
                }

                extensions ??= hdr.GetHeaderExtensions();

                foreach (var extension in extensions)
                {
                    if (extension.Id == midId)
                    {
                        var packetMid = SdesMidExtension.GetMid(extension.Data);
                        if (packetMid != null)
                        {
                            mid ??= packetMid;

                            if (packetMid == mediaStream.MediaID)
                            {
                                return mediaStream;
                            }
                        }

                        break;
                    }
                }
            }

            return null;
        }

        private MediaStream GetMediaStreamFromPayloadType(int payloadId)
        {
            foreach (var audioStream in AudioStreamList)
            {
                if (audioStream.RemoteTrack != null && audioStream.RemoteTrack.IsPayloadIDMatch(payloadId))
                {
                    return audioStream;
                }
                else if (audioStream.LocalTrack != null && audioStream.LocalTrack.IsPayloadIDMatch(payloadId))
                {
                    return audioStream;
                }
            }

            foreach (var videoStream in VideoStreamList)
            {
                if (videoStream.RemoteTrack != null && videoStream.RemoteTrack.IsPayloadIDMatch(payloadId))
                {
                    return videoStream;
                }
                else if (videoStream.LocalTrack != null && videoStream.LocalTrack.IsPayloadIDMatch(payloadId))
                {
                    return videoStream;
                }
            }

            foreach (var textStream in TextStreamList)
            {
                if (textStream.RemoteTrack != null && textStream.RemoteTrack.IsPayloadIDMatch(payloadId))
                {
                    return textStream;
                }
                else if (textStream.LocalTrack != null && textStream.LocalTrack.IsPayloadIDMatch(payloadId))
                {
                    return textStream;
                }
            }

            return null;
        }

        private MediaStream GetMediaStreamByRTPPort(int port)
        {
            foreach (var audioStream in AudioStreamList)
            {
                if (audioStream?.GetRTPChannel()?.RTPPort == port)
                {
                    return audioStream;
                }
            }

            foreach (var videoStream in VideoStreamList)
            {
                if (videoStream?.GetRTPChannel()?.RTPPort == port)
                {
                    return videoStream;
                }
            }

            foreach (var textStream in TextStreamList)
            {
                if (textStream?.GetRTPChannel()?.RTPPort == port)
                {
                    return textStream;
                }
            }

            return null;
        }

        private MediaStream GetMediaStream(uint ssrc)
        {
            foreach (var audioStream in AudioStreamList)
            {
                if (audioStream?.RemoteTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return audioStream;
                }
                else if (audioStream?.LocalTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return audioStream;
                }
            }

            foreach (var videoStream in VideoStreamList)
            {
                if (videoStream?.RemoteTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return videoStream;
                }
                else if (videoStream?.LocalTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return videoStream;
                }
            }

            foreach (var textStream in TextStreamList)
            {
                if (textStream?.RemoteTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return textStream;
                }
                else if (textStream?.LocalTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return textStream;
                }
            }

            return null;
        }

        /// <summary>
        /// Attempts to get MediaStream that matches a received RTCP report.
        /// </summary>
        /// <remarks>
        /// Each SSRC the compound packet carries is tried in turn until one is known. The sender's own
        /// SSRC is often unknown: a party that only receives media sends its reports and feedback from
        /// an SSRC that never appears in an RTP packet (RFC 3550 section 6.4.2), and a party can send
        /// a sender report before its first RTP packet arrives.
        /// </remarks>
        /// <param name="rtcpPkt">The RTCP compound packet received from the remote party.</param>
        /// <returns>If a match could be found an SSRC the MediaStream otherwise null.</returns>
        private MediaStream GetMediaStream(RTCPCompoundPacket rtcpPkt)
        {
            if (rtcpPkt.SenderReport is { } senderReport &&
                GetMediaStream(senderReport.SSRC) is { } senderStream)
            {
                return senderStream;
            }

            if (rtcpPkt.ReceiverReport is { } receiverReport &&
                GetMediaStream(receiverReport.SSRC) is { } receiverStream)
            {
                return receiverStream;
            }

            // The reception reports name the sources they're about, which are this session's own.
            foreach (var receptionReport in (rtcpPkt.SenderReport?.ReceptionReports ?? []).Concat(rtcpPkt.ReceiverReport?.ReceptionReports ?? []))
            {
                if (GetMediaStream(receptionReport.SSRC) is { } reportedStream)
                {
                    return reportedStream;
                }
            }

            foreach (var feedback in rtcpPkt.FeedbackMessages)
            {
                if (feedback.MediaSSRC != 0 &&
                    GetMediaStream(feedback.MediaSSRC) is { } feedbackStream)
                {
                    return feedbackStream;
                }

                // A Full Intra Request sets the media source SSRC to 0 and carries the
                // target SSRCs in its FCI entries (RFC 5104 section 4.3.1).
                if (feedback.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                    feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR &&
                    feedback.FeedbackSSRCs != null)
                {
                    foreach (var targetSsrc in feedback.FeedbackSSRCs)
                    {
                        if (targetSsrc != 0 && GetMediaStream(targetSsrc) is { } firStream)
                        {
                            return firStream;
                        }
                    }
                }
            }

            if (rtcpPkt.TWCCFeedback is { } twccFeedback &&
                GetMediaStream(twccFeedback.MediaSSRC) is { } twccStream)
            {
                return twccStream;
            }

            return null;
        }

        /// <summary>
        /// Allows additional control for sending raw RTP payloads (on the primary one). No framing or other processing is carried out.
        /// </summary>
        /// <param name="mediaType">The media type of the RTP packet being sent. Must be audio or video.</param>
        /// <param name="payload">The RTP packet payload.</param>
        /// <param name="timestamp">The timestamp to set on the RTP header.</param>
        /// <param name="markerBit">The value to set on the RTP header marker bit, should be 0 or 1.</param>
        /// <param name="payloadTypeID">The payload ID to set in the RTP header.</param>
        /// <param name="seqNum">The sequence number of the packet.</param>
        public void SendRtpRaw(SDPMediaTypesEnum mediaType, byte[] payload, uint timestamp, int markerBit, int payloadTypeID, ushort seqNum)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                AudioStream.SendRtpRaw(payload, timestamp, markerBit, payloadTypeID, seqNum);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                VideoStream?.SendRtpRaw(payload, timestamp, markerBit, payloadTypeID, seqNum);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                TextStream?.SendRtpRaw(payload, timestamp, markerBit, payloadTypeID, seqNum);
            }
        }

        /// <summary>
        /// Allows additional control for sending raw RTP payloads (on the primary one). No framing or other processing is carried out.
        /// </summary>
        /// <param name="mediaType">The media type of the RTP packet being sent. Must be audio or video.</param>
        /// <param name="payload">The RTP packet payload.</param>
        /// <param name="timestamp">The timestamp to set on the RTP header.</param>
        /// <param name="markerBit">The value to set on the RTP header marker bit, should be 0 or 1.</param>
        /// <param name="payloadTypeID">The payload ID to set in the RTP header.</param>
        public void SendRtpRaw(SDPMediaTypesEnum mediaType, byte[] payload, uint timestamp, int markerBit, int payloadTypeID)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                AudioStream.SendRtpRaw(payload, timestamp, markerBit, payloadTypeID);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                VideoStream?.SendRtpRaw(payload, timestamp, markerBit, payloadTypeID);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                TextStream?.SendRtpRaw(payload, timestamp, markerBit, payloadTypeID);
            }
        }

        /// <summary>
        /// Allows additional control for sending raw RTCP payloads (on the primary one).
        /// </summary>
        /// <param name="mediaType">The media type of the RTCP packet being sent. Must be audio or video.</param>
        /// <param name="payload">The RTCP packet payload.</param>
        public void SendRtcpRaw(SDPMediaTypesEnum mediaType, byte[] payload)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                AudioStream.SendRtcpRaw(payload);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                VideoStream?.SendRtcpRaw(payload);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                TextStream?.SendRtcpRaw(payload);
            }
        }

        /// <summary>
        /// Sets the remote end points for a media type supported by this RTP session. (on the primary one)
        /// </summary>
        /// <param name="mediaType">The media type, must be audio or video, to set the remote end point for.</param>
        /// <param name="rtpEndPoint">The remote end point for RTP packets corresponding to the media type.</param>
        /// <param name="rtcpEndPoint">The remote end point for RTCP packets corresponding to the media type.</param>
        public void SetDestination(SDPMediaTypesEnum mediaType, IPEndPoint rtpEndPoint, IPEndPoint rtcpEndPoint)
        {
            if (rtpSessionConfig.IsMediaMultiplexed)
            {
                SetGlobalDestination(rtpEndPoint, rtcpEndPoint);
            }
            else
            {
                if (mediaType == SDPMediaTypesEnum.audio)
                {
                    AudioStream.SetDestination(rtpEndPoint, rtcpEndPoint);
                }
                else if (mediaType == SDPMediaTypesEnum.video)
                {
                    VideoStream?.SetDestination(rtpEndPoint, rtcpEndPoint);
                }
                else if (mediaType == SDPMediaTypesEnum.text)
                {
                    TextStream?.SetDestination(rtpEndPoint, rtcpEndPoint);
                }
            }
        }

        /// <summary>
        /// Asks the remote party for a key frame on the first video stream, with a Picture Loss Indication or Full
        /// Intra Request, whichever is agreed. Call it when the video decoder can't decode what it's given, for example
        /// from a decoder's key frame required event. The stream asks by itself when packets are lost and can't be
        /// repaired. See <see cref="MediaStream.RequestKeyFrame"/>.
        /// </summary>
        /// <returns>True if a request was sent.</returns>
        public bool RequestKeyFrame() => VideoStream?.RequestKeyFrame() ?? false;

        /// <summary>
        /// Allows sending of RTCP feedback reports (on the primary one)
        /// </summary>
        /// <param name="mediaType">The media type of the RTCP report  being sent. Must be audio or video.</param>
        /// <param name="feedback">The feedback report to send.</param>
        public void SendRtcpFeedback(SDPMediaTypesEnum mediaType, RTCPFeedback feedback)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                AudioStream.SendRtcpFeedback(feedback);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                VideoStream?.SendRtcpFeedback(feedback);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                TextStream?.SendRtcpFeedback(feedback);
            }
        }

        /// <summary>
        /// Allows sending of RTCP TWCC feedback reports (on the primary one)
        /// </summary>
        /// <param name="mediaType">The media type of the RTCP report  being sent. Must be audio or video.</param>
        /// <param name="feedback">The feedback report to send.</param>
        public void SendRtcpTWCCFeedback(SDPMediaTypesEnum mediaType, RTCPTWCCFeedback feedback)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                AudioStream.SendRtcpTWCCFeedback(feedback);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                VideoStream?.SendRtcpTWCCFeedback(feedback);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                TextStream?.SendRtcpTWCCFeedback(feedback);
            }
        }

        /// <summary>
        /// Sends the RTCP report to the remote call party. (on the primary one)
        /// </summary>
        /// <param name="report">RTCP report to send.</param>
        public void SendRtcpReport(SDPMediaTypesEnum mediaType, RTCPCompoundPacket report)
        {
            if (mediaType == SDPMediaTypesEnum.audio)
            {
                AudioStream.SendRtcpReport(report);
            }
            else if (mediaType == SDPMediaTypesEnum.video)
            {
                VideoStream?.SendRtcpReport(report);
            }
            else if (mediaType == SDPMediaTypesEnum.text)
            {
                TextStream?.SendRtcpReport(report);
            }
        }

        /// <summary>
        /// Event handler for the RTP channel closure.
        /// </summary>
        private void OnRTPChannelClosed(string reason)
        {
            Close(reason);
        }

        /// <summary>
        /// Close the session if the instance is out of scope.
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            Close("disposed");
        }

        /// <summary>
        /// Close the session if the instance is out of scope.
        /// </summary>
        public virtual void Dispose()
        {
            Close("disposed");
        }
    }
}
