//-----------------------------------------------------------------------------
// Filename: RTCRtpCodec.cs
//
// Description: The W3C RTCRtpCodec dictionary, which names a codec for
// RTCRtpTransceiver.setCodecPreferences.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    /// <summary>
    /// A codec, as <see cref="RTCRtpTransceiver.setCodecPreferences"/> takes it: its MIME type, clock rate,
    /// channels and SDP fmtp line.
    /// </summary>
    /// <remarks>
    /// As specified at https://www.w3.org/TR/webrtc/#dom-rtcrtpcodec. The constructors that take an
    /// <see cref="AudioFormat"/> or <see cref="VideoFormat"/> give the codec of one of the formats a local track
    /// was created with, which is what <see cref="RTCRtpTransceiver.setCodecPreferences"/> compares against.
    /// </remarks>
    public class RTCRtpCodec
    {
        /// <summary>
        /// The codec's MIME media type and subtype, such as "video/VP9" or "audio/opus".
        /// </summary>
        public string mimeType { get; set; }

        /// <summary>
        /// The codec's RTP clock rate in Hz, as its SDP rtpmap has it.
        /// </summary>
        public uint clockRate { get; set; }

        /// <summary>
        /// For audio, the number of channels. Not present for video.
        /// </summary>
        public ushort? channels { get; set; }

        /// <summary>
        /// The codec's SDP fmtp parameters, without the "a=fmtp:" and payload type, if it has any.
        /// </summary>
        public string sdpFmtpLine { get; set; }

        /// <summary>
        /// Creates an empty codec, to set the fields of.
        /// </summary>
        public RTCRtpCodec()
        { }

        /// <summary>
        /// The codec of an audio format, such as one of the formats an audio track was created with.
        /// </summary>
        public RTCRtpCodec(AudioFormat format) : this(new SDPAudioVideoMediaFormat(format))
        { }

        /// <summary>
        /// The codec of a video format, such as one of the formats a video track was created with.
        /// </summary>
        public RTCRtpCodec(VideoFormat format) : this(new SDPAudioVideoMediaFormat(format))
        { }

        /// <summary>
        /// The codec of an SDP format.
        /// </summary>
        internal RTCRtpCodec(SDPAudioVideoMediaFormat format)
        {
            var (name, rtpClockRate, channelCount) = GetCodec(format);

            mimeType = $"{format.Kind}/{name}";
            clockRate = (uint)rtpClockRate;
            channels = format.Kind == SDPMediaTypesEnum.audio ? (ushort?)channelCount : null;
            sdpFmtpLine = string.IsNullOrWhiteSpace(format.Fmtp) ? null : format.Fmtp.Trim();
        }

        /// <summary>
        /// Whether this codec names an SDP format, by the W3C codec dictionary match (W3C WebRTC section 5.4,
        /// setCodecPreferences, with the asymmetrical parameters compared too): the same MIME type, ignoring
        /// case, clock rate and channels, and an fmtp with the same parameters, in any order, or neither with
        /// one.
        /// </summary>
        internal bool Matches(SDPAudioVideoMediaFormat format)
        {
            if (format.IsEmpty() || string.IsNullOrWhiteSpace(mimeType))
            {
                return false;
            }

            var (name, rtpClockRate, channelCount) = GetCodec(format);

            if (!string.Equals(mimeType.Trim(), $"{format.Kind}/{name}", StringComparison.OrdinalIgnoreCase) ||
                clockRate != (uint)rtpClockRate)
            {
                return false;
            }

            var formatChannels = format.Kind == SDPMediaTypesEnum.audio ? (ushort?)channelCount : null;
            if (channels != formatChannels)
            {
                return false;
            }

            return HaveSameParameters(sdpFmtpLine, format.Fmtp);
        }

        /// <summary>
        /// Whether this names RED, ULPFEC, FlexFEC or rtx, which the track's own settings add rather than codec
        /// preferences (<see cref="RTCRtpTransceiver.setCodecPreferences"/>).
        /// </summary>
        internal bool IsManagedByTheTrack
        {
            get
            {
                var mime = mimeType?.Trim() ?? string.Empty;
                int slash = mime.IndexOf('/');
                var subtype = slash < 0 ? mime : mime.Substring(slash + 1);
                return string.Equals(subtype, "red", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(subtype, "ulpfec", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(subtype, "rtx", StringComparison.OrdinalIgnoreCase) ||
                    subtype.StartsWith("flexfec", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// A format's codec name, RTP clock rate and channels, from its rtpmap, or for a static payload type
        /// without one, from the well-known format.
        /// </summary>
        private static (string name, int clockRate, int channels) GetCodec(SDPAudioVideoMediaFormat format)
        {
            if (format.Rtpmap != null && SDPAudioVideoMediaFormat.TryParseRtpmap(format.Rtpmap, out var name, out var rtpClockRate, out var channelCount))
            {
                return (name, rtpClockRate, channelCount);
            }

            return (format.Name(), format.RtpClockRate(), format.Channels());
        }

        /// <summary>
        /// Whether two fmtp lines have the same parameters: names ignoring case, values compared as they are,
        /// in any order. A line with no parameters is the same as none.
        /// </summary>
        private static bool HaveSameParameters(string a, string b)
        {
            var aParameters = ParseParameters(a);
            var bParameters = ParseParameters(b);

            if (aParameters.Count != bParameters.Count)
            {
                return false;
            }

            foreach (var parameter in aParameters)
            {
                if (!bParameters.TryGetValue(parameter.Key, out var value) || !string.Equals(value, parameter.Value, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static Dictionary<string, string> ParseParameters(string fmtp)
        {
            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(fmtp))
            {
                return parameters;
            }

            foreach (var parameter in fmtp.Split(';').Select(x => x.Trim()))
            {
                if (parameter.Length == 0)
                {
                    continue;
                }

                int equals = parameter.IndexOf('=');
                if (equals < 0)
                {
                    // A value without a name, telephone-event's "0-16" say.
                    parameters[parameter] = string.Empty;
                }
                else
                {
                    parameters[parameter.Substring(0, equals).Trim()] = parameter.Substring(equals + 1).Trim();
                }
            }

            return parameters;
        }

        /// <summary>
        /// The codec as text, for logs.
        /// </summary>
        public override string ToString() =>
            $"{mimeType}/{clockRate}{(channels.HasValue ? $"/{channels}" : string.Empty)}{(sdpFmtpLine != null ? $" {sdpFmtpLine}" : string.Empty)}";
    }
}
