//-----------------------------------------------------------------------------
// Filename: SdpCodecPreferences.cs
//
// Description: A transceiver's codec preferences (W3C WebRTC section 5.4,
// setCodecPreferences) as offers and answers apply them (RFC 9429 sections
// 4.2.6, 5.2.1 and 5.3.1).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
// 20 Dec 2026  Claude          A preference chooses the formats of its own configuration where there are any
//                              (issue #675).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Applies a transceiver's codec preferences to the formats of an offer or answer. The preferences are
    /// entries of the local track's supported formats (<see cref="MediaStreamTrack.SupportedCapabilities"/>), in
    /// the application's order. They choose and order the media codecs. The formats that aren't codecs (RED,
    /// ULPFEC, FlexFEC, rtx, telephone-event and comfort noise) follow their own settings, and an rtx goes with
    /// the codec it retransmits.
    /// <para>
    /// A preference chooses the formats with its own configuration (<see cref="SdpFmtpConfiguration.IsSameConfiguration"/>)
    /// where there are any, and otherwise all those it covers. That only differs for H.264, where Baseline and
    /// Constrained Baseline cover each other: a preference for Constrained Baseline takes only an offer's
    /// Constrained Baseline formats from an offer with both, as libwebrtc, which tells the two profiles apart,
    /// does, so an application can answer with one H.264 format (issue #675), and still takes Baseline from an
    /// offer without Constrained Baseline, as SIP phones often make.
    /// </para>
    /// </summary>
    internal static class SdpCodecPreferences
    {
        /// <summary>
        /// Whether codec preferences choose a format: an audio or video codec, not RED, ULPFEC, FlexFEC, rtx,
        /// telephone-event or comfort noise.
        /// </summary>
        public static bool IsChosenByPreferences(SDPAudioVideoMediaFormat format)
        {
            if (format.IsEmpty())
            {
                return false;
            }

            switch (format.Kind)
            {
                case SDPMediaTypesEnum.video:
                    return format.IsVideoMediaCodec;

                case SDPMediaTypesEnum.audio:
                    var name = format.Name();
                    return !format.IsRed && !format.IsRtx && !format.IsUlpfec && !format.IsFlexfec &&
                        !string.Equals(name, SDP.TELEPHONE_EVENT_ATTRIBUTE, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(name, "CN", StringComparison.OrdinalIgnoreCase);

                default:
                    return false;
            }
        }

        /// <summary>
        /// The preferences that still apply: those still among the track's supported formats, which can have
        /// changed since they were set. Null when that leaves no codec, which is the same as no preferences (W3C
        /// WebRTC section 4.4.2: preferences filtered down to nothing are treated as not set).
        /// </summary>
        /// <param name="preferences">The preferences set, or null.</param>
        /// <param name="supported">The local track's supported formats.</param>
        public static List<SDPAudioVideoMediaFormat> Current(List<SDPAudioVideoMediaFormat> preferences, List<SDPAudioVideoMediaFormat> supported)
        {
            if (preferences == null || preferences.Count == 0 || supported == null)
            {
                return null;
            }

            var current = preferences.Where(preference => supported.Any(format => IsSameFormat(format, preference))).ToList();
            return current.Any(IsChosenByPreferences) ? current : null;
        }

        /// <summary>
        /// Whether two lists of preferences are the same, both null included.
        /// </summary>
        public static bool AreSame(List<SDPAudioVideoMediaFormat> a, List<SDPAudioVideoMediaFormat> b)
        {
            if (a == null || b == null)
            {
                return a == null && b == null;
            }

            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!IsSameFormat(a[i], b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Applies preferences to the formats of an offer or answer: the codecs a preference chooses
        /// (<see cref="Choose"/>), in the preferences' order, then the formats preferences don't choose in the
        /// order they had, less an rtx whose codec was left out (RFC 9429 sections 5.2.1 and 5.3.1). Codecs no
        /// preference chooses are left out, and the result can have none. Without preferences the formats are
        /// returned as they are.
        /// </summary>
        /// <param name="formats">The formats of the offer or answer, or what a remote description agreed.</param>
        /// <param name="preferences">The preferences, or null for none.</param>
        public static List<SDPAudioVideoMediaFormat> Apply(List<SDPAudioVideoMediaFormat> formats, List<SDPAudioVideoMediaFormat> preferences)
        {
            if (formats == null || preferences == null)
            {
                return formats;
            }

            var choices = preferences.Where(IsChosenByPreferences).Select(preference => Choose(preference, formats)).ToList();

            var codecs = formats
                .Select((format, index) => (format, index, rank: choices.FindIndex(choice => choice.Contains(index))))
                .Where(x => x.rank >= 0)
                .OrderBy(x => x.rank)
                .ThenBy(x => x.index)
                .Select(x => x.format);

            var others = formats.Where(format => !IsChosenByPreferences(format));

            return SDPAudioVideoMediaFormat.WithoutOrphanRtx(codecs.Concat(others).ToList());
        }

        /// <summary>
        /// The formats of an offer, with the preferred codecs the formats have none of added: the formats an
        /// exchange agreed can have left out ones the track supports, which a later offer includes (RFC 9429
        /// section 5.2.2). One added keeps its payload type if no stream uses it, otherwise takes a free dynamic
        /// one (RFC 3551 section 6), and is left out if there's none. Its rtx isn't added.
        /// </summary>
        /// <param name="formats">The offer's formats for the stream.</param>
        /// <param name="preferences">The preferences, entries of the track's supported formats.</param>
        /// <param name="usedPayloadIds">The payload types the offer's streams use.</param>
        public static List<SDPAudioVideoMediaFormat> WithPreferredCodecs(List<SDPAudioVideoMediaFormat> formats, List<SDPAudioVideoMediaFormat> preferences, ISet<int> usedPayloadIds)
        {
            var result = formats.ToList();
            var used = new HashSet<int>(usedPayloadIds);
            used.UnionWith(formats.Select(x => x.ID));

            foreach (var preference in preferences.Where(IsChosenByPreferences))
            {
                if (result.Any(format => IsChosenByPreferences(format) && Covers(preference, format)))
                {
                    continue;
                }

                int id = preference.ID;
                if (used.Contains(id))
                {
                    id = Enumerable.Range(SDPAudioVideoMediaFormat.DYNAMIC_ID_MIN, SDPAudioVideoMediaFormat.DYNAMIC_ID_MAX - SDPAudioVideoMediaFormat.DYNAMIC_ID_MIN + 1)
                        .FirstOrDefault(x => !used.Contains(x));

                    if (id == 0)
                    {
                        continue;
                    }
                }

                result.Add(id == preference.ID ? preference : preference.WithUpdatedID(id));
                used.Add(id);
            }

            return result;
        }

        /// <summary>
        /// The codecs among the formats that a preference chooses, by index: those it covers with its own media
        /// format configuration if there are any, otherwise all those it covers. Its configuration is as our
        /// offers have it, so an H.264 one without packetization-mode is in mode 1
        /// (<see cref="SdpFmtpConfiguration.WithOurPacketizationMode"/>).
        /// </summary>
        private static HashSet<int> Choose(SDPAudioVideoMediaFormat preference, List<SDPAudioVideoMediaFormat> formats)
        {
            var covered = Enumerable.Range(0, formats.Count)
                .Where(index => IsChosenByPreferences(formats[index]) && Covers(preference, formats[index]))
                .ToList();

            var configured = SdpFmtpConfiguration.WithOurPacketizationMode(preference);
            var same = covered.Where(index => SdpFmtpConfiguration.IsSameConfiguration(configured, formats[index])).ToList();

            return new HashSet<int>(same.Count > 0 ? same : covered);
        }

        /// <summary>
        /// The same payload type, rtpmap and fmtp.
        /// </summary>
        public static bool IsSameFormat(SDPAudioVideoMediaFormat a, SDPAudioVideoMediaFormat b) =>
            a.ID == b.ID &&
            a.Kind == b.Kind &&
            string.Equals(a.Rtpmap?.Trim(), b.Rtpmap?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Fmtp?.Trim() ?? string.Empty, b.Fmtp?.Trim() ?? string.Empty, StringComparison.Ordinal);

        /// <summary>
        /// Whether a preference, one of our supported formats, covers a format: the same codec and, for H.264,
        /// H.265 and VP9, a configuration it covers. That's the rule negotiation agrees formats by
        /// (<see cref="SDPAudioVideoMediaFormat.GetCompatibleFormats"/>), so a preference chooses among the
        /// formats its supported format agreed. Payload types aren't compared: an agreed format has the offer's.
        /// </summary>
        private static bool Covers(SDPAudioVideoMediaFormat preference, SDPAudioVideoMediaFormat format) =>
            SDPAudioVideoMediaFormat.AreMatch(format, preference) && SdpFmtpConfiguration.Covers(preference, format);
    }
}
