//-----------------------------------------------------------------------------
// Filename: SDPMediaFormat.cs
//
// Description: 
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// ??	        Aaron Clauson	Created, Hobart, Australia.
// 18 Oct 2020  Aaron Clauson   Renamed from SDPMediaFormat to SDPAudioVideoMediaFormat.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polyfills;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Represents a single media format within a media announcement. Often the whole media format can
    /// be represented and described by a single character, e.g. "0" without additional info represents
    /// standard "PCMU", "8" represents "PCMA" etc. For other media types that have variable parameters
    /// additional attributes can be provided.
    /// </summary>
    /// <remarks>This struct is designed to be immutable. If new information becomes available for a 
    /// media format, such as when parsing further into an SDP payload, a new media format should be
    /// created.
    /// TODO: With C#9 the struct could become a "record" type.
    /// </remarks>
    public struct SDPAudioVideoMediaFormat
    {
        public const int DYNAMIC_ID_MIN = 96;
        public const int DYNAMIC_ID_MAX = 127;
        public const int DEFAULT_AUDIO_CHANNEL_COUNT = 1;

        public static SDPAudioVideoMediaFormat Empty = new SDPAudioVideoMediaFormat() { _isEmpty = true };

        private static readonly string[] s_wellKnownMediaFormatNames = CreateWellKnownMediaFormatNames();

        internal static bool IsWellKnownFormat(int id)
            => (uint)id < (uint)s_wellKnownMediaFormatNames.Length
                && s_wellKnownMediaFormatNames[id] is not null;

        private static string[] CreateWellKnownMediaFormatNames()
        {
            var names = new string[(int)SDPWellKnownMediaFormatsEnum.H263 + 1];
            foreach (SDPWellKnownMediaFormatsEnum format in Enum.GetValues(typeof(SDPWellKnownMediaFormatsEnum)))
            {
                names[(int)format] = format.ToString();
            }

            return names;
        }

        /// <summary>
        /// Indicates whether the format is for audio or video.
        /// </summary>
        public SDPMediaTypesEnum Kind { get; }

        /// <summary>
        /// The mandatory ID for the media format. Warning, even though some ID's are normally used to represent
        /// a standard media type, e.g "0" for "PCMU" etc, there is no guarantee that's the case. "0" can be used
        /// for any media format if there is a format attribute describing it. In the absence of a format attribute
        /// then it is required that it represents a standard media type.
        /// 
        /// Note (rj2): FormatID MUST be string (not int), in case ID is 't38' and type is 'image'
        /// Note to above: The FormatID is always numeric for profile "RTP/AVP" and "RTP/SAVP", see 
        /// https://tools.ietf.org/html/rfc4566#section-5.14 and section on "fmt":
        /// "If the [proto] sub-field is "RTP/AVP" or "RTP/SAVP" the [fmt]
        /// sub-fields contain RTP payload type numbers"
        /// In the case of T38 the format name is "t38" but the formatID must be set as a dynamic ID.
        /// <code>
        /// // Example
        /// // Note in this example "0" is representing a standard format so the format attribute is optional.
        /// m=audio 12228 RTP/AVP 0 101         // "0" and "101" are media format ID's.
        /// a=rtpmap:0 PCMU/8000                // "0" is the media format ID.
        /// a=rtpmap:101 telephone-event/8000   // "101" is the media format ID.
        /// a=fmtp:101 0-16
        /// </code>
        /// <code> 
        /// // t38 example from https://tools.ietf.org/html/rfc4612.
        /// m=audio 6800 RTP/AVP 0 98 
        /// a=rtpmap:98 t38/8000 
        /// a=fmtp:98 T38FaxVersion=2;T38FaxRateManagement=transferredTCF
        /// </code>
        /// </summary>
        public int ID { get; }

        /// <summary>
        /// The optional rtpmap attribute properties for the media format. For standard media types this is not necessary.
        /// <code>
        /// // Example
        /// a=rtpmap:0 PCMU/8000
        /// a=rtpmap:101 telephone-event/8000 ← "101 telephone-event/8000" is the rtpmap properties.
        /// a=fmtp:101 0-16
        /// </code>
        /// </summary>
        public string Rtpmap { get; }

        /// <summary>
        /// The optional format parameter attribute for the media format. For standard media types this is not necessary.
        /// <code>
        /// // Example
        /// a=rtpmap:0 PCMU/8000
        /// a=rtpmap:101 telephone-event/8000 
        /// a=fmtp:101 0-16                     ← "101 0-16" is the fmtp attribute.
        /// </code>
        /// </summary>
        public string Fmtp { get; }

        /// <summary>
        /// The RTCP feedback types (RFC 4585 "a=rtcp-fb" values) a locally created video format offers
        /// when no explicit list has been set on it.
        /// <list type="bullet">
        /// <item>"nack": generic NACK, lets the receiver ask for lost packets to be sent again.</item>
        /// <item>"nack pli": Picture Loss Indication, lets the receiver ask for a key frame.</item>
        /// <item>"ccm fir": Full Intra Request (RFC 5104), the same request used by many SIP phones.</item>
        /// <item>"transport-cc": transport wide congestion control feedback.</item>
        /// </list>
        /// Set this to change the default for the whole process, for example to an empty list to stop
        /// advertising RTCP feedback.
        /// </summary>
        public static IReadOnlyList<string> DefaultVideoRtcpFeedbackMessages { get; set; } =
            new[] { RTCP_FEEDBACK_NACK, RTCP_FEEDBACK_NACK_PLI, RTCP_FEEDBACK_CCM_FIR, RTCP_FEEDBACK_TRANSPORT_CC };

        public const string RTCP_FEEDBACK_NACK = "nack";
        public const string RTCP_FEEDBACK_NACK_PLI = "nack pli";
        public const string RTCP_FEEDBACK_CCM_FIR = "ccm fir";
        public const string RTCP_FEEDBACK_TRANSPORT_CC = "transport-cc";
        public const string RTCP_FEEDBACK_GOOG_REMB = "goog-remb";

        /// <summary>
        /// Explicit RTCP feedback list for this format, or null to use the default for its kind.
        /// Formats parsed from an SDP always carry an explicit (possibly empty) list.
        /// </summary>
        private string[] _rtcpFeedbackMessages;

        /// <summary>
        /// The empty list <see cref="WithUpdatedRtcpFeedbackMessages"/> sets when LINQ shares one (.NET 10 does),
        /// or null when LINQ allocates a new empty array each time. Formats compare this list by reference, so
        /// parsed formats share an empty list only when LINQ would.
        /// </summary>
        private static readonly string[] s_sharedEmptyRtcpFeedbackMessages = GetSharedEmptyRtcpFeedbackMessages();

        /// <summary>
        /// True if an explicit RTCP feedback list has been set, for example because the format was
        /// parsed from a remote SDP or negotiated, rather than falling back to the defaults.
        /// </summary>
        public bool HasExplicitRtcpFeedbackMessages => _rtcpFeedbackMessages != null;

        /// <summary>
        /// The RTCP feedback types ("a=rtcp-fb" values, e.g. "nack pli", "ccm fir") supported for this format.
        /// For a locally created video format this is <see cref="DefaultVideoRtcpFeedbackMessages"/>. For a
        /// format parsed from an SDP it is the list the remote party advertised and, once negotiated, the
        /// intersection of both parties' lists. Only written to SDP for video formats.
        /// </summary>
        public IEnumerable<string> SupportedRtcpFeedbackMessages =>
            _rtcpFeedbackMessages ??
            (Kind == SDPMediaTypesEnum.video ? (IEnumerable<string>)(DefaultVideoRtcpFeedbackMessages ?? Array.Empty<string>()) : Array.Empty<string>());

        /// <summary>
        /// The standard name of the media format.
        /// <code>
        /// // Example
        /// a=rtpmap:0 PCMU/8000                ← "PCMU" is the media format name.
        /// a=rtpmap:101 telephone-event/8000 
        /// a=fmtp:101 0-16
        /// </code>
        /// </summary>
        //public string Name { get; set; }

        private bool _isEmpty;

        /// <summary>
        /// Creates a new SDP media format for a well known media type. Well known type are those that use 
        /// ID's less than 96 and don't require rtpmap or fmtp attributes.
        /// </summary>
        public SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum knownFormat)
        {
            Kind = AudioVideoWellKnown.WellKnownAudioFormats.ContainsKey(knownFormat) ? SDPMediaTypesEnum.audio :
                SDPMediaTypesEnum.video;

            ID = (int)knownFormat;
            Rtpmap = null;
            Fmtp = null;
            _isEmpty = false;

            if (Kind == SDPMediaTypesEnum.audio)
            {
                var audioFormat = AudioVideoWellKnown.WellKnownAudioFormats[knownFormat];
                Rtpmap = SetRtpmap(audioFormat.FormatName, audioFormat.RtpClockRate, audioFormat.ChannelCount);
            }
            else
            {
                var videoFormat = AudioVideoWellKnown.WellKnownVideoFormats[knownFormat];
                Rtpmap = SetRtpmap(videoFormat.FormatName, videoFormat.ClockRate, 0);
            }
        }

        public bool IsH264
        {
            get
            {
                return Rtpmap.AsSpan().Trim().StartsWith("H264", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool IsAV1
        {
            get
            {
                return MatchesCodecName("AV1");
            }
        }

        public bool IsMJPEG
        {
            get
            {
                return Rtpmap.AsSpan().Trim().StartsWith("JPEG", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool isH265
        {
            get
            {
                return Rtpmap.AsSpan().Trim().StartsWith("H265", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool IsRed => MatchesCodecName("red");

        public bool IsUlpfec => MatchesCodecName("ulpfec");

        public bool IsFlexfec => MatchesCodecName("flexfec") || MatchesCodecName("flexfec-03");

        internal bool IsRtx => MatchesCodecName("rtx");

        public bool IsVideoMediaCodec =>
            Kind == SDPMediaTypesEnum.video &&
            !IsRed &&
            !IsUlpfec &&
            !IsFlexfec &&
            !IsRtx &&
            !_isEmpty;

        /// <summary>
        /// The formats less any rtx format whose apt doesn't name another of them. RFC 4588 section 8.1: apt
        /// "MUST be used to map the retransmission payload type to the associated original stream payload
        /// type", so an rtx left behind when the format it retransmits is dropped, or one with no apt, makes
        /// the m= line invalid. Browsers refuse a description that has one.
        /// </summary>
        internal static List<SDPAudioVideoMediaFormat> WithoutOrphanRtx(List<SDPAudioVideoMediaFormat> formats)
        {
            if (formats == null || !formats.Any(x => x.IsRtx))
            {
                return formats;
            }

            return formats.Where(format => !format.IsRtx ||
                (format.TryGetAssociatedPayloadID(out var apt) && formats.Any(x => x.ID == apt && !x.IsRtx))).ToList();
        }

        /// <summary>
        /// The payload type an rtx format retransmits, from its fmtp's apt parameter (RFC 4588 section 8.1).
        /// </summary>
        private bool TryGetAssociatedPayloadID(out int apt)
        {
            apt = 0;
            return TryGetWebRtcParameter(Fmtp, "apt", out var value) &&
                int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out apt);
        }

        internal static SDPAudioVideoMediaFormat CreateRedFormat(int id, int clockRate = 90000)
            => new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, id, "red", clockRate);

        internal static SDPAudioVideoMediaFormat CreateUlpfecFormat(int id, int clockRate = 90000)
            => new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, id, "ulpfec", clockRate);

        /// <summary>
        /// Whether SIPSorcery can send and receive a remote party's format as its fmtp describes it. An H.264 format
        /// has to be packetization mode 1, the only one <see cref="H264Packetiser"/> sends: it fragments with FU-A,
        /// which mode 0 doesn't allow (RFC 6184 section 6.2), and an H.264 format without packetization-mode is
        /// mode 0 (section 8.1). JPEG and H.265 have no packetization-mode, and are refused with one other than 1.
        /// </summary>
        public bool CheckCompatible()
        {
            if (IsH264 || IsMJPEG || isH265)
            {
                if (TryGetWebRtcParameter(Fmtp, "packetization-mode", out var packetizationMode))
                {
                    return packetizationMode.SequenceEqual("1".AsSpan());
                }

                return !IsH264;
            }
            return true;
        }

        private static bool TryGetWebRtcParameter(string input, ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
        {
            value = default;
            if (string.IsNullOrEmpty(input))
            {
                return false;
            }

            var found = false;
            Span<Range> keyValueRange = stackalloc Range[3];
            var inputSpan = input.AsSpan();
            foreach (var pairRange in inputSpan.Split(';'))
            {
                var pair = inputSpan[pairRange];
                if (pair.Split(keyValueRange, '=') == 2 &&
                    pair[keyValueRange[0]].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair[keyValueRange[1]].Trim();
                    found = true;
                }
            }

            return found;
        }

        private bool MatchesCodecName(string codecName)
        {
            if (!TryParseRtpmap(Rtpmap, out var name, out _, out _))
            {
                return false;
            }

            if (string.Equals(name, codecName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return name.Length > codecName.Length &&
                name.StartsWith(codecName, StringComparison.OrdinalIgnoreCase) &&
                !char.IsDigit(name[codecName.Length]);
        }


        /// <summary>
        /// Creates a new SDP media format for a dynamic media type. Dynamic media types are those that use 
        /// ID's between 96 and 127 inclusive and require an rtpmap attribute and optionally an fmtp attribute.
        /// </summary>
        public SDPAudioVideoMediaFormat(SDPMediaTypesEnum kind, int id, string rtpmap, string fmtp = null)
        {
            if (id < 0 || id > DYNAMIC_ID_MAX)
            {
                throw new ApplicationException($"SDP media format IDs must be between 0 and {DYNAMIC_ID_MAX}.");
            }
            else if (string.IsNullOrWhiteSpace(rtpmap))
            {
                throw new ArgumentNullException("rtpmap", "The rtpmap parameter cannot be empty for a dynamic SDPMediaFormat.");
            }

            Kind = kind;
            ID = id;
            Rtpmap = rtpmap;
            Fmtp = fmtp;
            _isEmpty = false;
        }

        /// <summary>
        /// Creates a new SDP media format for a dynamic media type. Dynamic media types are those that use 
        /// ID's between 96 and 127 inclusive and require an rtpmap attribute and optionally an fmtp attribute.
        /// </summary>
        public SDPAudioVideoMediaFormat(SDPMediaTypesEnum kind, int id, string name, int clockRate, int channels = DEFAULT_AUDIO_CHANNEL_COUNT, string fmtp = null)
        {
            if (id < 0 || id > DYNAMIC_ID_MAX)
            {
                throw new ApplicationException($"SDP media format ID must be between 0 and {DYNAMIC_ID_MAX}.");
            }
            else if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentNullException("name", "The name parameter cannot be empty for a dynamic SDPMediaFormat.");
            }

            Kind = kind;
            ID = id;
            Rtpmap = null;
            Fmtp = fmtp;
            _isEmpty = false;

            Rtpmap = SetRtpmap(name, clockRate, channels);
        }

        /// <summary>
        /// Creates a new SDP media format from a Audio Format instance. The Audio Format contains the 
        /// equivalent information to the SDP format object but has well defined audio properties separate
        /// from the SDP serialisation.
        /// </summary>
        /// <param name="audioFormat">The Audio Format to map to an SDP format.</param>
        public SDPAudioVideoMediaFormat(AudioFormat audioFormat)
        {
            Kind = SDPMediaTypesEnum.audio;
            ID = audioFormat.FormatID;
            Rtpmap = null;
            Fmtp = audioFormat.Parameters;
            _isEmpty = false;

            Rtpmap = SetRtpmap(audioFormat.FormatName, audioFormat.RtpClockRate, audioFormat.ChannelCount);
        }

        /// <summary>
        /// Creates a new SDP media format from a Video Format instance. The Video Format contains the 
        /// equivalent information to the SDP format object but has well defined video properties separate
        /// from the SDP serialisation.
        /// </summary>
        /// <param name="videoFormat">The Video Format to map to an SDP format.</param>
        public SDPAudioVideoMediaFormat(VideoFormat videoFormat)
        {
            Kind = SDPMediaTypesEnum.video;
            ID = videoFormat.FormatID;
            Rtpmap = null;
            Fmtp = videoFormat.Parameters;
            _isEmpty = false;

            Rtpmap = SetRtpmap(videoFormat.FormatName, videoFormat.ClockRate);
        }

        public SDPAudioVideoMediaFormat(TextFormat textFormat)
        {
            Kind = SDPMediaTypesEnum.text;
            ID = textFormat.FormatID;
            Rtpmap = null;
            Fmtp = textFormat.Parameters;
            _isEmpty = false;

            Rtpmap = SetRtpmap(textFormat.FormatName, textFormat.ClockRate);
        }

        private string SetRtpmap(string name, int clockRate, int channels = DEFAULT_AUDIO_CHANNEL_COUNT) => Kind == SDPMediaTypesEnum.video || Kind == SDPMediaTypesEnum.text
                ? $"{name}/{clockRate}"
                : (channels == DEFAULT_AUDIO_CHANNEL_COUNT) ? $"{name}/{clockRate}" : $"{name}/{clockRate}/{channels}";

        public bool IsEmpty() => _isEmpty;
        public int ClockRate()
        {
            if (Kind == SDPMediaTypesEnum.video)
            {
                return ToVideoFormat().ClockRate;
            }
            else if (Kind == SDPMediaTypesEnum.text)
            {
                return ToTextFormat().ClockRate;
            }
            else
            {
                return ToAudioFormat().ClockRate;
            }
        }

        /// <summary>
        /// The clock rate that this format's RTP timestamps are expressed in. This is the same as
        /// <seealso cref="ClockRate"/> except for G722, where RFC3551 section 4.5.2 keeps the RTP
        /// clock rate at 8000 even though the codec samples at 16000.
        /// </summary>
        /// <returns>The RTP timestamp clock rate in Hz.</returns>
        public int RtpClockRate()
        {
            if (Kind == SDPMediaTypesEnum.video)
            {
                return ToVideoFormat().ClockRate;
            }
            else if (Kind == SDPMediaTypesEnum.text)
            {
                return ToTextFormat().ClockRate;
            }
            else
            {
                return ToAudioFormat().RtpClockRate;
            }
        }

        public int Channels() => Kind == SDPMediaTypesEnum.video || Kind == SDPMediaTypesEnum.text
                ? 0
                : TryParseRtpmap(Rtpmap, out _, out _, out var channels) ? channels : DEFAULT_AUDIO_CHANNEL_COUNT;

        public string Name()
        {
            // Rtpmap taks priority over well known media type as ID's can be changed.
            if (Rtpmap != null && TryParseRtpmap(Rtpmap, out var name, out _, out _))
            {
                return name;
            }
            else if ((uint)ID < (uint)s_wellKnownMediaFormatNames.Length)
            {
                // If no rtpmap available then it must be a well known format.
                return s_wellKnownMediaFormatNames[ID];
            }
            else
            {
                return null;
            }
        }

        /// <summary>
        /// Creates a new media format based on an existing format but with a different ID.
        /// The typical case for this is during the SDP offer/answer exchange the dynamic format ID's for the
        /// equivalent type need to be adjusted by one party.
        /// </summary>
        /// <param name="id">The ID to set on the new format.</param>
        /// <returns>A new format.</returns>
        public SDPAudioVideoMediaFormat WithUpdatedID(int id) =>
            new SDPAudioVideoMediaFormat(Kind, id, Rtpmap, Fmtp) { _rtcpFeedbackMessages = _rtcpFeedbackMessages };

        public SDPAudioVideoMediaFormat WithUpdatedRtpmap(string rtpmap) =>
            new SDPAudioVideoMediaFormat(Kind, ID, rtpmap, Fmtp) { _rtcpFeedbackMessages = _rtcpFeedbackMessages };

        public SDPAudioVideoMediaFormat WithUpdatedFmtp(string fmtp) =>
            new SDPAudioVideoMediaFormat(Kind, ID, Rtpmap, fmtp) { _rtcpFeedbackMessages = _rtcpFeedbackMessages };

        /// <summary>
        /// Creates a new format with an explicit list of RTCP feedback types ("a=rtcp-fb" values).
        /// Duplicates are removed (case insensitive) and the order is preserved.
        /// </summary>
        /// <param name="rtcpFeedbackMessages">The feedback types, e.g. "nack pli". Null reverts to the defaults.</param>
        public SDPAudioVideoMediaFormat WithUpdatedRtcpFeedbackMessages(IEnumerable<string> rtcpFeedbackMessages)
        {
            var copy = this;
            copy._rtcpFeedbackMessages = rtcpFeedbackMessages?
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(NormaliseRtcpFeedback)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return copy;
        }

        /// <summary>
        /// Gets the RTCP feedback types listed by both formats, in the order of this format's list.
        /// </summary>
        public IEnumerable<string> GetCommonRtcpFeedbackMessages(SDPAudioVideoMediaFormat other)
        {
            var otherFeedback = other.SupportedRtcpFeedbackMessages.Select(NormaliseRtcpFeedback).ToList();
            return SupportedRtcpFeedbackMessages
                .Select(NormaliseRtcpFeedback)
                .Where(x => otherFeedback.Contains(x, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>
        /// Collapses internal white space so "nack  pli" and "nack pli" compare equal.
        /// </summary>
        /// <summary>
        /// Gets the RTCP feedback types this format lists and the other doesn't.
        /// </summary>
        internal List<string> GetRtcpFeedbackMessagesNotIn(SDPAudioVideoMediaFormat other)
        {
            var otherFeedback = other.SupportedRtcpFeedbackMessages.Select(NormaliseRtcpFeedback).ToList();
            return SupportedRtcpFeedbackMessages
                .Select(NormaliseRtcpFeedback)
                .Where(x => !otherFeedback.Contains(x, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string NormaliseRtcpFeedback(string feedback) =>
            string.Join(" ", feedback.Split(new[] { ' ', '	' }, StringSplitOptions.RemoveEmptyEntries));

        /// <summary>
        /// Gets the same text as <see cref="NormaliseRtcpFeedback"/> for a feedback type parsed from an SDP, which
        /// has no leading or trailing white space, without allocating for the common types.
        /// </summary>
        internal static string GetNormalisedRtcpFeedback(ReadOnlySpan<char> feedback) => feedback switch
        {
            RTCP_FEEDBACK_NACK => RTCP_FEEDBACK_NACK,
            RTCP_FEEDBACK_NACK_PLI => RTCP_FEEDBACK_NACK_PLI,
            RTCP_FEEDBACK_CCM_FIR => RTCP_FEEDBACK_CCM_FIR,
            RTCP_FEEDBACK_TRANSPORT_CC => RTCP_FEEDBACK_TRANSPORT_CC,
            RTCP_FEEDBACK_GOOG_REMB => RTCP_FEEDBACK_GOOG_REMB,

            // Without a tab or a double space there is no white space to collapse.
            _ when feedback.IndexOf('\t') < 0 && feedback.IndexOf("  ".AsSpan()) < 0 => feedback.ToString(),
            _ => NormaliseRtcpFeedback(feedback.ToString()),
        };

        /// <summary>
        /// Creates a new format with the feedback types parsed from an SDP, already normalised and with case
        /// insensitive duplicates removed, giving the same result as <see cref="WithUpdatedRtcpFeedbackMessages"/>.
        /// </summary>
        internal SDPAudioVideoMediaFormat WithParsedRtcpFeedbackMessages(ReadOnlySpan<string> rtcpFeedbackMessages)
        {
            var copy = this;

            // Span ToArray always returns a shared empty array, so a new one is created when LINQ would create one.
            copy._rtcpFeedbackMessages = rtcpFeedbackMessages.IsEmpty
                ? s_sharedEmptyRtcpFeedbackMessages ?? new string[0]
                : rtcpFeedbackMessages.ToArray();
            return copy;
        }

        private static string[] GetSharedEmptyRtcpFeedbackMessages()
        {
            var first = default(SDPAudioVideoMediaFormat).WithUpdatedRtcpFeedbackMessages(new List<string>())._rtcpFeedbackMessages;
            var second = default(SDPAudioVideoMediaFormat).WithUpdatedRtcpFeedbackMessages(new List<string>())._rtcpFeedbackMessages;
            return ReferenceEquals(first, second) ? first : null;
        }

        /// <summary>
        /// Maps an audio SDP media type to a media abstraction layer audio format.
        /// </summary>
        /// <returns>An audio format value.</returns>
        public AudioFormat ToAudioFormat()
        {
            // Rtpmap takes priority over well known media type as ID's can be changed.
            if (Rtpmap != null && TryParseRtpmap(Rtpmap, out var name, out int rtpClockRate, out int channels))
            {
                int clockRate = rtpClockRate;

                // G722 is a special case. It's the only audio format that uses the wrong RTP clock rate.
                // It sets 8000 in the SDP but then expects samples to be sent as 16KHz.
                // See https://tools.ietf.org/html/rfc3551#section-4.5.2.
                if (string.Equals(name, "G722", StringComparison.OrdinalIgnoreCase) && rtpClockRate == 8000)
                {
                    clockRate = 16000;
                }

                return new AudioFormat(ID, name?.ToUpper(), clockRate, rtpClockRate, channels, Fmtp);
            }
            else if (ID < DYNAMIC_ID_MIN
                && Enum.TryParse<SDPWellKnownMediaFormatsEnum>(Name(), out var wellKnownFormat)
                && AudioVideoWellKnown.WellKnownAudioFormats.ContainsKey(wellKnownFormat))
            {
                return AudioVideoWellKnown.WellKnownAudioFormats[wellKnownFormat];
            }
            else
            {
                return AudioFormat.Empty;
            }
        }

        /// <summary>
        /// Maps a video SDP media type to a media abstraction layer video format.
        /// </summary>
        /// <returns>A video format value.</returns>
        public VideoFormat ToVideoFormat()
        {
            // Rtpmap taks priority over well known media type as ID's can be changed.
            // But we don't currently support any of the well known video types any way.
            if (TryParseRtpmap(Rtpmap, out var name, out int clockRate, out _))
            {
                return new VideoFormat(ID, name?.ToUpper(), clockRate, Fmtp);
            }
            else
            {
                return VideoFormat.Empty;
            }
        }

        /// <summary>
        /// Maps a video SDP media type to a media abstraction layer text format.
        /// </summary>
        /// <returns>A text format value.</returns>
        public TextFormat ToTextFormat()
        {
            // Rtpmap taks priority over well known media type as ID's can be changed.
            // But we don't currently support any of the well known text types any way.
            if (TryParseRtpmap(Rtpmap, out var name, out int clockRate, out _))
            {
                return new TextFormat(ID, name, clockRate, Fmtp);
            }
            else
            {
                return TextFormat.Empty;
            }
        }

        /// <summary>
        /// For two formats to be a match only the codec and rtpmap parameters need to match. The
        /// fmtp parameter does not matter.
        /// </summary>
        public static bool AreMatch(SDPAudioVideoMediaFormat format1, SDPAudioVideoMediaFormat format2)
        {
            // rtpmap takes priority as well known format ID's can be overruled.
            if (format1.Rtpmap != null && format2.Rtpmap != null)
            {
                if (format1.Rtpmap.AsSpan().Trim().Equals(format2.Rtpmap.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            if (format1.ID < DYNAMIC_ID_MIN
                && format1.ID == format2.ID
                && string.Equals(format1.Name(), format2.Name(), StringComparison.OrdinalIgnoreCase))
            {
                // Well known format type.
                return true;
            }
            return false;

        }

        /// <summary>
        /// Attempts to get the compatible formats between two lists: the formats of the first, the remote party's,
        /// that SIPSorcery can use (<see cref="CheckCompatible"/>) and a format of the second, ours, matches
        /// (<see cref="AreMatch"/>). For H.264, H.265 and VP9 that format has to cover the remote one's media format
        /// configuration too, which an answer has to keep (RFC 6184 section 8.2.2, RFC 7798 section 7.2.2, RFC 9628
        /// section 6.1.2): an H.264 profile we didn't declare isn't compatible, though Baseline and Constrained
        /// Baseline cover each other. A video format keeps only the RTCP feedback both have.
        /// </summary>
        /// <param name="a">The remote party's formats.</param>
        /// <param name="b">Our formats.</param>
        /// <returns>A list of media formats that are compatible for BOTH lists, the first list's entries in its order.</returns>
        public static List<SDPAudioVideoMediaFormat> GetCompatibleFormats(List<SDPAudioVideoMediaFormat> a, List<SDPAudioVideoMediaFormat> b)
        {
            List<SDPAudioVideoMediaFormat> compatible = new List<SDPAudioVideoMediaFormat>();

            if (a == null || a.Count == 0)
            {
                // Preferable to return an empty list.
                //throw new ArgumentNullException("a", "The first media format list supplied was empty.");
            }
            else if (b == null || b.Count == 0)
            {
                // Preferable to return an empty list.
                //throw new ArgumentNullException("b", "The second media format list supplied was empty.");
            }
            else
            {
                foreach (var format in a)
                {
                    if (!format.CheckCompatible())
                    {
                        continue;
                    }

                    foreach (var match in b)
                    {
                        if (AreMatch(format, match) && SdpFmtpConfiguration.Covers(match, format))
                        {
                            // Only keep the RTCP feedback types both parties support (RFC 4585 section 4.2).
                            compatible.Add(format.Kind == SDPMediaTypesEnum.video
                                ? format.WithUpdatedRtcpFeedbackMessages(format.GetCommonRtcpFeedbackMessages(match))
                                : format);
                            break;
                        }
                    }
                }
            }

            return compatible;
        }

        /// <summary>
        /// Sort capabilities array based on another capability array
        /// </summary>
        /// <param name="capabilities"></param>
        /// <param name="priorityOrder"></param>
        public static void SortMediaCapability(List<SDPAudioVideoMediaFormat> capabilities, List<SDPAudioVideoMediaFormat> priorityOrder)
        {
            //Fix Capabilities Order
            if (priorityOrder != null && capabilities != null)
            {
                capabilities.Sort((a, b) =>
                {
                    //Sort By Indexes
                    var aSort = priorityOrder.FindIndex(c => c.ID == a.ID);
                    var bSort = priorityOrder.FindIndex(c => c.ID == b.ID);

                    //Sort Values
                    if (aSort < 0)
                    {
                        aSort = int.MaxValue;
                    }
                    if (bSort < 0)
                    {
                        bSort = int.MaxValue;
                    }

                    return aSort.CompareTo(bSort);
                });
            }
        }

        /// <summary>
        /// Parses an rtpmap attribute in the form "name/clock" or "name/clock/channels".
        /// </summary>
        public static bool TryParseRtpmap(string rtpmap, out string name, out int clockRate, out int channels)
        {
            name = null;
            clockRate = 0;
            channels = DEFAULT_AUDIO_CHANNEL_COUNT;

            if (string.IsNullOrWhiteSpace(rtpmap))
            {
                return false;
            }
            else
            {
                var rtpmapSpan = rtpmap.AsSpan().Trim();
                var nameSpan = default(ReadOnlySpan<char>);
                var clockRateSpan = default(ReadOnlySpan<char>);
                var channelsSpan = default(ReadOnlySpan<char>);
                var fieldIndex = 0;

                foreach (var fieldRange in rtpmapSpan.Split('/'))
                {
                    var field = rtpmapSpan[fieldRange].Trim();

                    if (fieldIndex == 0)
                    {
                        nameSpan = field;
                    }
                    else if (fieldIndex == 1)
                    {
                        clockRateSpan = field;
                    }
                    else if (fieldIndex == 2)
                    {
                        channelsSpan = field;
                        break;
                    }

                    fieldIndex++;
                }

                if (fieldIndex >= 1)
                {
                    if (!int.TryParse(clockRateSpan, out clockRate))
                    {
                        return false;
                    }

                    if (!channelsSpan.IsEmpty && !int.TryParse(channelsSpan, out channels))
                    {
                        return false;
                    }

                    name = nameSpan.ToString();
                    return true;
                }
                else
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Attempts to get a common SDP media format that supports telephone events. 
        /// If compatible an RTP event format will be returned that matches the local format with the remote format.
        /// </summary>
        /// <param name="a">The first of supported media formats.</param>
        /// <param name="b">The second of supported media formats.</param>
        /// <returns>An SDP media format with a compatible RTP event format.</returns>
        public static SDPAudioVideoMediaFormat GetCommonRtpEventFormat(List<SDPAudioVideoMediaFormat> a, List<SDPAudioVideoMediaFormat> b)
        {
            if (a == null || b == null || a.Count == 0 || b.Count == 0)
            {
                return Empty;
            }
            else
            {
                // Check if RTP events are supported and if required adjust the local format ID.
                var aEventFormat = GetFormatForName(a, SDP.TELEPHONE_EVENT_ATTRIBUTE);
                var bEventFormat = GetFormatForName(b, SDP.TELEPHONE_EVENT_ATTRIBUTE);

                if (!aEventFormat.IsEmpty() && !bEventFormat.IsEmpty())
                {
                    // Both support RTP events. If using different format ID's choose the first one.
                    return aEventFormat;
                }
                else
                {
                    return Empty;
                }
            }
        }

        /// <summary>
        /// Attempts to get a matching entry in a list of media formats for a specific format name.
        /// </summary>
        /// <param name="formats">The list of formats to search.</param>
        /// <param name="formatName">The format name to search for.</param>
        /// <returns>If found the matching format or the empty format if not.</returns>
        public static SDPAudioVideoMediaFormat GetFormatForName(List<SDPAudioVideoMediaFormat> formats, string formatName)
        {
            if (formats == null || formats.Count == 0)
            {
                return Empty;
            }
            else
            {
                return formats.Any(x => string.Equals(x.Name(), formatName, StringComparison.OrdinalIgnoreCase)) ?
                   formats.First(x => string.Equals(x.Name(), formatName, StringComparison.OrdinalIgnoreCase)) :
                   Empty;
            }
        }
    }
}
