//-----------------------------------------------------------------------------
// Filename: RTCRtpTransceiver.cs
//
// Description: The W3C RTCRtpTransceiver for one of a peer connection's audio
// or video streams. So far it has the mid and setCodecPreferences.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
// 20 Dec 2026  Claude          Stream made public, for the track event.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    /// <summary>
    /// One of a peer connection's audio or video streams, its m-line in the SDP, from
    /// <see cref="RTCPeerConnection.getTransceivers"/>.
    /// </summary>
    /// <remarks>
    /// As specified at https://www.w3.org/TR/webrtc/#rtcrtptransceiver-interface, with only the mid and
    /// setCodecPreferences so far, and <see cref="kind"/>, which the W3C API reads from the receiver's track. Its
    /// <see cref="Stream"/>, the SIPSorcery stream, takes the place of the W3C sender and receiver.
    /// </remarks>
    public sealed class RTCRtpTransceiver
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<RTCRtpTransceiver>();

        internal RTCRtpTransceiver(MediaStream stream)
        {
            Stream = stream;
        }

        /// <summary>
        /// The SIPSorcery stream the transceiver is for, an <see cref="AudioStream"/> or a
        /// <see cref="VideoStream"/>: the media the remote party sends on the transceiver's m-line is raised
        /// by its events, such as <see cref="MediaStream.OnRtpPacketReceivedByIndex"/> and
        /// <see cref="VideoStream.OnVideoFrameReceivedByIndex"/>, and the peer connection's events of the same
        /// name with its <see cref="MediaStream.Index"/>. Not part of the W3C API, which has the receiver's
        /// track instead.
        /// </summary>
        public MediaStream Stream { get; }

        /// <summary>
        /// Whether the remote party sends to the transceiver, as far as track events go: set once a track event
        /// is raised for it, cleared by a description that stops it receiving. W3C WebRTC's [[FiredDirection]],
        /// receiving or not.
        /// </summary>
        internal bool IsReceiveFired { get; set; }

        /// <summary>
        /// The media ID of the stream's m-line, once the remote description has given it one; otherwise null.
        /// </summary>
        public string mid => Stream.MediaID;

        /// <summary>
        /// Whether the transceiver is for audio or video. The W3C API has this as the kind of the receiver's
        /// track.
        /// </summary>
        public SDPMediaTypesEnum kind => Stream.MediaType;

        /// <summary>
        /// Sets which codecs the transceiver's m-line has in the offers and answers created from now on, and
        /// in which order (W3C WebRTC section 5.4, RFC 9429 section 4.2.6). It doesn't start a negotiation,
        /// and what's sent changes only once an exchange agrees it.
        /// </summary>
        /// <param name="codecs">The codecs, most preferred first, from the formats the stream's local track
        /// was created with (<see cref="RTCRtpCodec(SIPSorceryMedia.Abstractions.VideoFormat)"/>). Null or
        /// empty clears the preferences.</param>
        /// <remarks>
        /// <para>An offer has the codecs of the local track that are in the list, in its order. An answer has
        /// the ones the remote offer has too, in the list's order whatever the offer's (RFC 9429 section
        /// 5.3.1), and rejects the m-line if that leaves none. What's sent follows the answer's order.</para>
        /// <para>The list chooses the audio and video codecs. RED, ULPFEC, rtx, telephone-event and comfort
        /// noise follow the track's own settings, and an rtx goes with the codec it retransmits. Entries for
        /// RED, ULPFEC, FlexFEC and rtx are taken and ignored even if the track has no such format, since
        /// SIPSorcery adds those itself: a list copied from a browser's capabilities works.</para>
        /// <para>Preferences set before a remote offer arrives apply to it as it's set, so the formats
        /// negotiated events and what's sent follow them straight away. Preferences set after it, before
        /// createAnswer, choose the answer's codecs from what the offer agreed and take effect when the
        /// answer is set as the local description. If they leave none of those codecs, the answer has all of
        /// them, with a warning logged, where RFC 9429 section 5.3.1 would reject the m-line.</para>
        /// </remarks>
        /// <exception cref="ArgumentException">A codec isn't one of the local track's formats, or the list has
        /// only RED, FEC, rtx, telephone-event or comfort noise (the W3C InvalidModificationError). The
        /// preferences are left as they were.</exception>
        /// <exception cref="InvalidOperationException">The stream has no local track yet.</exception>
        public void setCodecPreferences(IEnumerable<RTCRtpCodec> codecs)
        {
            var list = codecs?.ToList();

            if (list == null || list.Count == 0)
            {
                Stream.CodecPreferences = null;
                logger.LogDebug("The {MediaType} transceiver's codec preferences were cleared.", kind);
                return;
            }

            var supported = Stream.LocalTrack?.SupportedCapabilities;
            if (supported == null)
            {
                throw new InvalidOperationException($"The {kind} transceiver has no local track, so it has no codecs to prefer yet.");
            }

            var preferences = new List<SDPAudioVideoMediaFormat>();

            foreach (var codec in list)
            {
                if (codec == null)
                {
                    throw new ArgumentException("A codec preference is null (InvalidModificationError).", nameof(codecs));
                }

                bool found = false;
                foreach (var format in supported)
                {
                    if (codec.Matches(format))
                    {
                        found = true;

                        // A codec listed again keeps its first place (W3C WebRTC section 5.4).
                        if (!preferences.Any(preference => SdpCodecPreferences.IsSameFormat(preference, format)))
                        {
                            preferences.Add(format);
                        }
                        break;
                    }
                }

                if (!found && !codec.IsManagedByTheTrack)
                {
                    throw new ArgumentException($"The codec {codec} isn't one of the {kind} track's formats (InvalidModificationError).", nameof(codecs));
                }
            }

            if (!preferences.Any(SdpCodecPreferences.IsChosenByPreferences))
            {
                throw new ArgumentException("The codec preferences have only RED, FEC, rtx, telephone-event or comfort noise, and no codec to send (InvalidModificationError).", nameof(codecs));
            }

            Stream.CodecPreferences = preferences;
            logger.LogDebug("The {MediaType} transceiver's codec preferences are {Codecs}.", kind, string.Join(", ", preferences.Select(x => x.Rtpmap)));
        }
    }
}
