//-----------------------------------------------------------------------------
// Filename: MediaStreamTrack.cs
//
// Description: Represents a one-way audio or video stream. In a typical call
// a media session could have 4 tracks, local and remote audio and video.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 26 Aug 2020	Aaron Clauson	Refactored from RTPSession.
// 15 Oct 2020  Aaron Clauson   Added media format map lookup class.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    public class MediaStreamTrack
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<MediaStreamTrack>();

        /// <summary>
        /// The type of media stream represented by this track. Must be audio or video.
        /// </summary>
        public SDPMediaTypesEnum Kind { get; private set; }

        private RtpRedundancyOptions _redundancy;

        /// <summary>
        /// Optional RTP redundancy for this local video track. Set before SDP negotiation;
        /// changing this value takes effect on the next negotiation. Only None or Red | Ulpfec
        /// is supported. The default is None.
        /// </summary>
        public RtpRedundancyOptions Redundancy
        {
            get => _redundancy;
            set
            {
                ValidateRedundancy(value);
                _redundancy = value;
            }
        }

        /// <summary>
        /// Optional FEC policy for this track. Null uses the library defaults. Assigning a
        /// policy does not enable redundancy; configure Redundancy before negotiating.
        /// Policy changes take effect on the next negotiation.
        /// </summary>
        public RtpUlpfecConfig FecConfig { get; set; }

        internal void ValidateRedundancy() => ValidateRedundancy(_redundancy);

        private void ValidateRedundancy(RtpRedundancyOptions value)
        {
            const RtpRedundancyOptions supported = RtpRedundancyOptions.Red | RtpRedundancyOptions.Ulpfec;
            if ((value & ~supported) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown RTP redundancy options.");
            }
            if (value != RtpRedundancyOptions.None && value != supported)
            {
                throw new ArgumentException("RED and ULPFEC must be enabled together.", nameof(value));
            }
            if (value != RtpRedundancyOptions.None && (Kind != SDPMediaTypesEnum.video || IsRemote))
            {
                throw new InvalidOperationException("RTP redundancy can only be enabled on a local video track.");
            }
        }

        /// <summary>
        /// The value used in the RTP Synchronisation Source header field for media packets
        /// sent using this media stream.
		/// Be careful that the RTP Synchronisation Source header field should not be changed
		/// unless specific implementations require it. By default this value is chosen randomly,
		/// with the intent that no two synchronization sources within the same RTP session
		/// will have the same SSRC.
        /// </summary>
        public uint Ssrc { get; set; }

        /// <summary>
        /// The last seqnum received from the remote peer for this stream.
        /// </summary>
        public ushort LastRemoteSeqNum { get; internal set; }

        // The value used in the RTP Sequence Number header field for media packets.
        public ushort SeqNum { get { return (ushort)m_seqNum; } internal set { m_seqNum = value; } }

        /// <summary>
        /// For a remote track, the last abs-capture-time header extension received on it: when the frame was captured,
        /// on the remote party's sender report clock, and the RTP timestamp of the packet it came in. Null until one has
        /// been received. The extension has to have been agreed, see <see cref="AbsCaptureTimeExtension"/>.
        /// </summary>
        public TimestampPair LastAbsoluteCaptureTimestamp{ get; internal set; }

        /// <summary>
        /// The value used in the RTP Timestamp header field for media packets
        /// sent using this media stream.
        /// </summary>
        public uint Timestamp { get; internal set; }

        /// <summary>
        /// Indicates whether this track was sourced by a remote connection.
        /// </summary>
        public bool IsRemote { get; set; }

        /// <summary>
        /// By default audio channels will support DTMF via telephone events. To opt
        /// out of DTMF support set this property to true.
        /// </summary>
        public bool NoDtmfSupport { get; set; }

        /// <summary>
        /// The media capabilities supported by this track. Once an offer/answer exchange has completed,
        /// the formats it agreed. A local track's formats have our own fmtp where a codec's fmtp is each
        /// side's own declaration (Opus, VP8, AV1, telephone-event), and for H.264, H.265 and VP9 ours with the
        /// offer's media format configuration, so they're what our SDP says we receive; the remote track's have
        /// the remote party's, what it asked us to send.
        /// </summary>
        public List<SDPAudioVideoMediaFormat> Capabilities { get; internal set; }

        /// <summary>
        /// The formats this track supports, which a remote offer is negotiated against. Negotiation
        /// replaces <see cref="Capabilities"/> with the formats it agreed and never changes this list, so
        /// what one exchange left out can come back in the next (RFC 4585 section 4.2, RFC 3264 section 8).
        /// It starts as the same list as <see cref="Capabilities"/>, so changes an application makes to that
        /// list before the first negotiation count, and <see cref="RestrictCapabilities(SDPAudioVideoMediaFormat)"/>
        /// sets both.
        /// </summary>
        internal List<SDPAudioVideoMediaFormat> SupportedCapabilities { get; private set; }

        /// <summary>
        ///  a=extmap - Mapping for RTP header extensions
        /// </summary>
        public Dictionary<int, RTPHeaderExtension> HeaderExtensions { get; internal set; }

        /// <summary>
        /// Represents the original and default stream status for the track. This is set
        /// when the track is created and does not change. It allows tracks to be set back to
        /// their original state after being put on hold etc. For example if a track is
        /// added as receive only video source then when after on and off hold it needs to
        /// be known that the track reverts receive only rather than sendrecv.
        /// </summary>
        public MediaStreamStatusEnum DefaultStreamStatus { get; private set; }

        private MediaStreamStatusEnum _streamStatus;

        /// <summary>
        /// Holds the stream state of the track.
        /// </summary>
        /// <remarks>
        /// Changes are logged because this is what decides whether the track will send, and it is
        /// set from several places - an on hold request, an answer arriving, an application asking
        /// directly. When a call goes one way the question is always which of those last touched
        /// it, and a track that silently refuses to send is otherwise only visible as a warning
        /// per packet with nothing to say why.
        /// </remarks>
        public MediaStreamStatusEnum StreamStatus
        {
            get => _streamStatus;

            internal set
            {
                if (_streamStatus != value)
                {
                    logger.LogDebug(
                        "{Kind} {MediaType} track stream status {Previous} -> {Current}.",
                        IsRemote ? "Remote" : "Local", Kind, _streamStatus, value);
                }

                _streamStatus = value;
            }
        }

        /// <summary>
        /// The stream status the track had before an answer narrowed it: ours to an offer (RFC 3264
        /// section 6.1), for example sendrecv for a track that answered a sendonly offer recvonly, or the
        /// far end's to our offer, which says whether we send (section 7). The next offer, ours or the
        /// far end's, starts from this rather than from the narrowed status, so a call the far end takes
        /// off hold goes back to sending. Null when no answer has narrowed the track since the
        /// application last set its status.
        /// </summary>
        internal MediaStreamStatusEnum? StreamStatusBeforeAnswer { get; set; }

        /// <summary>
        /// The local track setting a remote offer gives a stream for an m-line no track of the application's was
        /// there for: recvonly for WebRTC audio and video, otherwise inactive. A track the application adds of
        /// the same kind takes its place, as W3C WebRTC's addTrack takes a transceiver that has no track and has
        /// never sent, as long as this one hasn't been set to send.
        /// </summary>
        internal bool IsPlaceholder { get; set; }

        /// <summary>
        /// The direction the application last set with SetMediaStreamStatus (W3C WebRTC's transceiver
        /// direction), or null if it hasn't set one. It tells a track the application made inactive, to hold
        /// a call (RFC 3264 section 8.4), from one an earlier exchange left inactive, in offers and answers.
        /// </summary>
        internal MediaStreamStatusEnum? ApplicationStreamStatus { get; set; }

        /// <summary>
        /// The direction an offer gives the track, the application's (RFC 9429 section 4.2.3, "even for
        /// re-offers"): the track's own, or the one it had before an answer narrowed it, so a call the far end
        /// holds isn't offered the recvonly that answering its hold left (RFC 6337 section 5.3: a UA that didn't
        /// start the hold offers sendrecv). If that's inactive because an earlier exchange left
        /// it so (an inactive or port 0 answer, a rejected or left out m-line), it's the direction the
        /// application last set, or the track's default if it set none.
        /// </summary>
        internal MediaStreamStatusEnum OfferStreamStatus
        {
            get
            {
                var status = StreamStatusBeforeAnswer ?? StreamStatus;
                return status == MediaStreamStatusEnum.Inactive ? ApplicationStreamStatus ?? DefaultStreamStatus : status;
            }
        }

        /// <summary>
        /// Narrows the stream status for an answer to an offer, keeping what it was before in
        /// <see cref="StreamStatusBeforeAnswer"/> (the first time, if it's narrowed more than once).
        /// </summary>
        /// <param name="status">The status for the answer.</param>
        internal void NarrowStreamStatusForAnswer(MediaStreamStatusEnum status)
        {
            if (status != StreamStatus)
            {
                StreamStatusBeforeAnswer ??= StreamStatus;
                StreamStatus = status;
            }
        }

        /// <summary>
        /// Puts back the stream status an earlier answer narrowed, ready to answer a new offer.
        /// </summary>
        internal void RestoreStreamStatusBeforeAnswer()
        {
            if (StreamStatusBeforeAnswer.HasValue)
            {
                StreamStatus = StreamStatusBeforeAnswer.Value;
                StreamStatusBeforeAnswer = null;
            }
        }

        /// <summary>
        /// If the SDP remote the remote party provides "a=ssrc" attributes, as specified
        /// in RFC5576, this property will hold the values. The list can be used when
        /// an RTP/RTCP packet is received and needs to be matched against a media type or 
        /// RTCP report.
        /// </summary>
        public Dictionary<uint, SDPSsrcAttribute> SdpSsrc { get; set; } = new Dictionary<uint, SDPSsrcAttribute>();

        private uint _maxBandwith = 0;

        /// <summary>
        /// If set to a non-zero value for local tracks then a Transport Independent Bandwidth (TIAS) attribute
        /// will be included in any SDP for the track's media announcement. For remote tracks thi a non-zero
        /// value indicates the a TIAS attribute was set in the remote SDP media announcement.
        /// The bandwith is specified in bits per seconds (bps).
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc3890.
        /// </remarks>
        public uint MaximumBandwidth
        {
            get => _maxBandwith;
            set
            {
                if (!IsRemote)
                {
                    _maxBandwith = value;
                }
                else
                {
                    logger.LogWarning("The maximum bandwith cannot be set for remote tracks.");
                }
            }
        }

        /// <summary>
        /// The value used in the RTP Sequence Number header field for media packets.
        /// Although valid values are all in the range of ushort, the underlying field is of type int,
        /// because Interlocked.CompareExchange is used to increment in a fast and thread-safe manner
        /// and there is no overload for ushort.
        /// </summary>
        private int m_seqNum;

        /// <summary>
        /// Creates a lightweight class to track a media stream track within an RTP session 
        /// When supporting RFC3550 (the standard RTP specification) the relationship between
        /// an RTP stream and session is 1:1. For WebRTC and RFC8101 there can be multiple
        /// streams per session.
        /// </summary>
        /// <param name="kind">The type of media for this stream. There can only be one
        /// stream per media type.</param>
        /// <param name="isRemote">True if this track corresponds to a media announcement from the 
        /// remote party.</param>
        /// <param name="capabilities">The capabilities for the track being added. Where the same media
        /// type is supported locally and remotely only the mutual capabilities can be used. This will
        /// occur if we receive an SDP offer (add track initiated by the remote party) and we need
        /// to remove capabilities we don't support.</param>
        /// <param name="streamStatus">The initial stream status for the media track. Defaults to
        /// send receive.</param>
        /// <param name="ssrcAttributes">Optional. If the track is being created from an SDP announcement this
        /// parameter contains a list of the SSRC attributes that should then match the RTP header SSRC value
        /// for this track.</param>
        public MediaStreamTrack(
            SDPMediaTypesEnum kind,
            bool isRemote,
            List<SDPAudioVideoMediaFormat> capabilities,
            MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv,
            List<SDPSsrcAttribute> ssrcAttributes = null, Dictionary<int, RTPHeaderExtension> headerExtensions = null)
        {
            Kind = kind;
            IsRemote = isRemote;
            Capabilities = capabilities;
            SupportedCapabilities = capabilities;
            StreamStatus = streamStatus;
            DefaultStreamStatus = streamStatus;
            HeaderExtensions = headerExtensions ?? new Dictionary<int, RTPHeaderExtension>();
            if (!isRemote)
            {
                Ssrc = Convert.ToUInt32(Crypto.GetRandomInt(0, Int32.MaxValue));

                // RFC 4568 section 6.4: the first sequence number SHOULD be below 2^15. If it wrapped before the
                // receiver had accepted a packet, the receiver's SRTP rollover counter would be one behind ours, and
                // it would reject everything after that.
                m_seqNum = Convert.ToUInt16(Crypto.GetRandomInt(0, short.MaxValue));

                // RFC 3550 section 5.1: the initial timestamp SHOULD be random, as the sequence number is.
                Timestamp = Crypto.GetRandomUInt();
            }

            // Add the source attributes from the remote SDP to help match RTP SSRC and RTCP CNAME values against
            // RTP and RTCP packets received from the remote party.
            if (ssrcAttributes?.Count > 0)
            {
                foreach (var ssrcAttr in ssrcAttributes)
                {
                    if (!SdpSsrc.ContainsKey(ssrcAttr.SSRC))
                    {
                        SdpSsrc.Add(ssrcAttr.SSRC, ssrcAttr);
                    }
                }
            }
        }

        /// <summary>
        /// Add a local text track.
        /// </summary>
        /// <param name="format">The text format that the local application supports.</param>
        /// <param name="streamStatus">Optional. The stream status for the text track, e.g. whether
        /// send and receive or only one of.</param>
        public MediaStreamTrack(
            TextFormat format,
            MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv) :
            this (SDPMediaTypesEnum.text, false, new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(format)}, streamStatus)
        { }

        /// <summary>
        /// Add a local text track.
        /// </summary>
        /// <param name="formats">The text formats that the local application supports, e.g. RED and the
        /// t140 format it carries.</param>
        /// <param name="streamStatus">Optional. The stream status for the text track, e.g. whether
        /// send and receive or only one of.</param>
        public MediaStreamTrack(
            List<TextFormat> formats,
            MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv) :
            this(SDPMediaTypesEnum.text, false, formats.Select(x => new SDPAudioVideoMediaFormat(x)).ToList(), streamStatus)
        { }

        /// <summary>
        /// Add a local audio track.
        /// </summary>
        /// <param name="format">The audio format that the local application supports.</param>
        /// <param name="streamStatus">Optional. The stream status for the audio track, e.g. whether
        /// send and receive or only one of.</param>
        public MediaStreamTrack(
            AudioFormat format,
            MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv) :
            this(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(format) }, streamStatus)
        { }

        /// <summary>
        /// Add a local audio track.
        /// </summary>
        /// <param name="formats">The audio formats that the local application supports.</param>
        /// <param name="streamStatus">Optional. The stream status for the audio track, e.g. whether
        /// send and receive or only one of.</param>
        public MediaStreamTrack(
        List<AudioFormat> formats,
        MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv) :
             this(SDPMediaTypesEnum.audio, false, formats.Select(x => new SDPAudioVideoMediaFormat(x)).ToList(), streamStatus)
        { }

        /// <summary>
        /// Add a local video track.
        /// </summary>
        /// <param name="format">The video format that the local application supports.</param>
        /// <param name="streamStatus">Optional. The stream status for the video track, e.g. whether
        /// send and receive or only one of.</param>
        public MediaStreamTrack(
           VideoFormat format,
           MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv) :
            this(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(format) }, streamStatus)
        { }

        /// <summary>
        /// Add a local video track.
        /// </summary>
        /// <param name="formats">The video formats that the local application supports.</param>
        /// <param name="streamStatus">Optional. The stream status for the video track, e.g. whether
        /// send and receive or only one of.</param>
        public MediaStreamTrack(
        List<VideoFormat> formats,
        MediaStreamStatusEnum streamStatus = MediaStreamStatusEnum.SendRecv) :
             this(SDPMediaTypesEnum.video, false, formats.Select(x => new SDPAudioVideoMediaFormat(x)).ToList(), streamStatus)
        { }

        /// <summary>
        /// Adds a local audio track based on one or more well known audio formats.
        /// There is no equivalent for a local video track as there is no support in this library for any of
        /// the well known video formats.
        /// </summary>
        /// <param name="wellKnownAudioFormats">One or more well known audio formats.</param>
        public MediaStreamTrack(params SDPWellKnownMediaFormatsEnum[] wellKnownAudioFormats)
            : this(wellKnownAudioFormats.Select(x => new AudioFormat(x)).ToList())
        { }

        /// <summary>
        /// Checks whether the payload ID in an RTP packet received from the remote call party
        /// is in this track's list.
        /// </summary>
        /// <param name="payloadID">The payload ID to check against.</param>
        /// <returns>True if the payload ID matches one of the codecs for this stream. False if not.</returns>
        public bool IsPayloadIDMatch(int payloadID)
        {
            return Capabilities?.Any(x => x.ID == payloadID) == true;
        }

        /// <summary>
        /// Checks whether a SSRC value from an RTP header or RTCP report matches
        /// a value expected for this track.
        /// </summary>
        /// <param name="ssrc">The SSRC value to check.</param>
        /// <returns>True if the SSRC value is expected for this track. False if not.</returns>
        public bool IsSsrcMatch(uint ssrc)
        {
            return ssrc == Ssrc || SdpSsrc.ContainsKey(ssrc);
        }

        /// <summary>
        /// Gets the matching audio or video format for a payload ID.
        /// </summary>
        /// <param name="payloadID">The payload ID to get the format for.</param>
        /// <returns>An audio or video format or null if no payload ID matched.</returns>
        public SDPAudioVideoMediaFormat? GetFormatForPayloadID(int payloadID)
        {
            // Called for every packet received, so without LINQ and the closure it needs.
            if (Capabilities != null)
            {
                foreach (var format in Capabilities)
                {
                    if (format.ID == payloadID)
                    {
                        return format;
                    }
                }
            }

            return SDPAudioVideoMediaFormat.Empty;
        }

        /// <summary>
        /// To restrict MediaStream Capabilties to one Audio/Video format. This Audio/Video format must already be present in the previous list or if the list is empty/null
        /// 
        /// Usefull once you have successfully created a connection with a Peer to use the same format even even others negocitions are performed
        /// </summary>
        /// <param name="sdpAudioVideoMediaFormat">The Audio/Video Format to restrict</param>
        /// <returns>True if the operation has been performed</returns>
        public Boolean RestrictCapabilities(SDPAudioVideoMediaFormat sdpAudioVideoMediaFormat)
        {
            Boolean result = true;
            if (Capabilities?.Count > 0)
            {
                result = (Capabilities.Exists(x => x.ID == sdpAudioVideoMediaFormat.ID));
            }

            if(result)
            {
                Capabilities = new List<SDPAudioVideoMediaFormat> { sdpAudioVideoMediaFormat };

                // Later offers are negotiated against this format alone too.
                SupportedCapabilities = Capabilities;
            }
            return true;
        }

        /// <summary>
        /// To restrict MediaStream Capabilties to one Video format. This Video format must already be present in the previous list or if the list is empty/null
        /// 
        /// Usefull once you have successfully created a connection with a Peer to use the same format even even others negocitions are performed
        /// </summary>
        /// <param name="videoFormat">The Video Format to restrict</param>
        /// <returns>True if the operation has been performed</returns>
        public Boolean RestrictCapabilities(VideoFormat videoFormat)
        {
            return RestrictCapabilities(new SDPAudioVideoMediaFormat(videoFormat) );
        }

        /// <summary>
        /// To restrict MediaStream Capabilties to one Audio format. This Audio format must already be present in the previous list or if the list is empty/null
        /// 
        /// Usefull once you have successfully created a connection with a Peer to use the same format even even others negocitions are performed
        /// </summary>
        /// <param name="audioFormat">The Audio Format to restrict</param>
        /// <returns>True if the operation has been performed</returns>
        public bool RestrictCapabilities(AudioFormat audioFormat)
        {
            return RestrictCapabilities(new SDPAudioVideoMediaFormat(audioFormat));
        }        

        /// <summary>
        /// Returns the next SeqNum to be used in the RTP Sequence Number header field for media packets
        /// sent using this media stream. 
        /// </summary>
        /// <returns></returns>
        public ushort GetNextSeqNum()
        {
            var actualSeqNum = m_seqNum;
            int expectedSeqNum;
            int attempts = 0;
            do
            {
                if (++attempts > 10)
                {
                    throw new ApplicationException("GetNextSeqNum did not return an the next SeqNum due to concurrent updates from other threads within 10 attempts.");
                }
                expectedSeqNum = actualSeqNum;
                int nextSeqNum = (actualSeqNum >= UInt16.MaxValue) ? (ushort)0 : (ushort)(actualSeqNum + 1);
                actualSeqNum = Interlocked.CompareExchange(ref m_seqNum, nextSeqNum, expectedSeqNum);
            } while (expectedSeqNum != actualSeqNum); // Try as long as compare-exchange was not successful; in most cases, only one iteration should be needed
            return (ushort)expectedSeqNum;
        }

    }
}
