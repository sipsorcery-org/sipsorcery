//-----------------------------------------------------------------------------
// Filename: SdpFmtpConfiguration.cs
//
// Description: The fmtp of an answer for the codecs whose fmtp mixes a media
// format configuration, used by both sides, with parameters that are each
// side's own: H.264, H.265 and VP9. The answer keeps the offer's configuration
// and says our own level and the rest of our own parameters.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Answers for codecs with a media format configuration in their fmtp. The configuration is used
    /// symmetrically: the answerer keeps it or removes the format, and an answer can't reuse an offer's payload
    /// type with another (RFC 6184 section 8.2.2, RFC 7798 section 7.2.2, RFC 9628 section 6.1.2). Everything
    /// else in the fmtp is the declaring side's own (the level within the rules below, the receive capabilities
    /// such as max-fs and max-mbps, and the parameter sets it sends), so the answer has ours.
    /// <list type="bullet">
    /// <item>H.264: the configuration is packetization-mode and profile-level-id without its level part. The
    /// level is ours when both sides say level-asymmetry-allowed=1, otherwise the lower of the offer's and ours
    /// (RFC 6184 section 8.2.2).</item>
    /// <item>H.265: the configuration is profile-space, profile-id, tier-flag, interop-constraints,
    /// profile-compatibility-indicator and tx-mode. level-id is ours if it isn't above the offer's, and so is
    /// max-recv-level-id (RFC 7798 sections 7.1 and 7.2.2).</item>
    /// <item>VP9: the configuration is profile-id (RFC 9628 section 6.1.2).</item>
    /// </list>
    /// A format of ours that doesn't say its level (no profile-level-id for H.264, no level-id for H.265) takes
    /// the offer's: by the RFCs it would be H.264's level 1 or H.265's level 3.1, which an application that left
    /// the parameter out rarely means, and the offer's level is what answers always had.
    /// </summary>
    internal static class SdpFmtpConfiguration
    {
        private const string H264_PACKETIZATION_MODE = "packetization-mode";
        private const string H264_PROFILE_LEVEL_ID = "profile-level-id";
        private const string H264_LEVEL_ASYMMETRY_ALLOWED = "level-asymmetry-allowed";

        /// <summary>
        /// Baseline at level 1, inferred when there's no profile-level-id (RFC 6184 section 8.1).
        /// </summary>
        private const string H264_DEFAULT_PROFILE_LEVEL_ID = "42000a";

        /// <summary>
        /// H.264 levels are ranked as twice level_idc, which puts level 1b (level_idc 9, or 11 with
        /// constraint_set3_flag for Baseline, Main and Extended) between level 1 (20) and level 1.1 (22).
        /// </summary>
        private const int H264_LEVEL_1B_RANK = 21;

        private const string H265_LEVEL_ID = "level-id";
        private const string H265_MAX_RECV_LEVEL_ID = "max-recv-level-id";
        private const string H265_PROFILE_ID = "profile-id";

        /// <summary>
        /// Level 3.1, inferred when there's no level-id (RFC 7798 section 7.1).
        /// </summary>
        private const int H265_DEFAULT_LEVEL_ID = 93;

        private static readonly string[] s_h265Configuration =
        {
            "profile-space", H265_PROFILE_ID, "tier-flag", "interop-constraints", "profile-compatibility-indicator", "tx-mode"
        };

        private const string VP9_PROFILE_ID = "profile-id";

        private enum ConfiguredCodec
        {
            None,
            H264,
            H265,
            VP9,
        }

        /// <summary>
        /// Whether a format's fmtp has a media format configuration: H.264, H.265 or VP9.
        /// </summary>
        internal static bool HasConfiguration(SDPAudioVideoMediaFormat format) => GetCodec(format) != ConfiguredCodec.None;

        /// <summary>
        /// Whether two formats of the same codec have the same media format configuration, the parameters left
        /// out counting as their defaults. Two formats of a codec without one always have.
        /// </summary>
        internal static bool IsSameConfiguration(SDPAudioVideoMediaFormat format, SDPAudioVideoMediaFormat other)
        {
            var codec = GetCodec(format);

            if (codec == ConfiguredCodec.None || codec != GetCodec(other))
            {
                return true;
            }

            var parameters = FmtpParameters.Parse(format.Fmtp);
            var otherParameters = FmtpParameters.Parse(other.Fmtp);

            switch (codec)
            {
                case ConfiguredCodec.H264:
                    return GetH264PacketizationMode(parameters) == GetH264PacketizationMode(otherParameters) &&
                        string.Equals(GetH264Profile(parameters), GetH264Profile(otherParameters), StringComparison.Ordinal);

                case ConfiguredCodec.H265:
                    foreach (var name in s_h265Configuration)
                    {
                        if (!string.Equals(GetH265Configuration(parameters, name), GetH265Configuration(otherParameters, name), StringComparison.Ordinal))
                        {
                            return false;
                        }
                    }
                    return true;

                default:
                    return GetInteger(parameters, VP9_PROFILE_ID, 0) == GetInteger(otherParameters, VP9_PROFILE_ID, 0);
            }
        }

        /// <summary>
        /// The fmtp of our answer for an offered format of a codec with a configuration: ours, with the offer's
        /// configuration and the level the rules allow (see <see cref="SdpFmtpConfiguration"/>).
        /// </summary>
        /// <param name="offered">The offer's format.</param>
        /// <param name="ours">Our format of the same codec, best with the same configuration.</param>
        /// <returns>The answer's fmtp, or null for none.</returns>
        internal static string GetAnswerFmtp(SDPAudioVideoMediaFormat offered, SDPAudioVideoMediaFormat ours)
        {
            var codec = GetCodec(offered);

            if (codec == ConfiguredCodec.None)
            {
                return offered.Fmtp;
            }

            var offer = FmtpParameters.Parse(offered.Fmtp);
            var answer = FmtpParameters.Parse(ours.Fmtp);

            switch (codec)
            {
                case ConfiguredCodec.H264:
                    AnswerH264(offer, answer);
                    break;

                case ConfiguredCodec.H265:
                    AnswerH265(offer, answer);
                    break;

                default:
                    answer.Set(VP9_PROFILE_ID, offer.Get(VP9_PROFILE_ID));
                    break;
            }

            return answer.ToString();
        }

        private static ConfiguredCodec GetCodec(SDPAudioVideoMediaFormat format)
        {
            var name = format.Name();

            if (string.Equals(name, "H264", StringComparison.OrdinalIgnoreCase))
            {
                return ConfiguredCodec.H264;
            }
            else if (string.Equals(name, "H265", StringComparison.OrdinalIgnoreCase))
            {
                return ConfiguredCodec.H265;
            }
            else if (string.Equals(name, "VP9", StringComparison.OrdinalIgnoreCase))
            {
                return ConfiguredCodec.VP9;
            }

            return ConfiguredCodec.None;
        }

        private static void AnswerH264(FmtpParameters offer, FmtpParameters answer)
        {
            answer.Set(H264_PACKETIZATION_MODE, offer.Get(H264_PACKETIZATION_MODE));

            var offerProfileLevelId = offer.Get(H264_PROFILE_LEVEL_ID);
            var ourProfileLevelId = answer.Get(H264_PROFILE_LEVEL_ID);

            if (ourProfileLevelId == null ||
                !TryParseH264ProfileLevelId(ourProfileLevelId, out _, out _, out var ourLevel) ||
                !TryParseH264ProfileLevelId(offerProfileLevelId ?? H264_DEFAULT_PROFILE_LEVEL_ID, out var profileIdc, out var profileIop, out var offerLevel))
            {
                // No level of ours to say (or one that can't be read): the offer's profile-level-id, level and all.
                answer.Set(H264_PROFILE_LEVEL_ID, offerProfileLevelId);
                return;
            }

            // With level asymmetry each side says the highest level it receives; without, the answer's level can't be
            // above the offer's and the lower of the two is used both ways (RFC 6184 section 8.2.2).
            var levelAsymmetry = IsOne(offer.Get(H264_LEVEL_ASYMMETRY_ALLOWED)) && IsOne(answer.Get(H264_LEVEL_ASYMMETRY_ALLOWED));
            var level = levelAsymmetry ? ourLevel : Math.Min(offerLevel, ourLevel);

            answer.Set(H264_PROFILE_LEVEL_ID, level == offerLevel
                ? offerProfileLevelId
                : FormatH264ProfileLevelId(profileIdc, profileIop, offerLevel, level));
        }

        private static void AnswerH265(FmtpParameters offer, FmtpParameters answer)
        {
            foreach (var name in s_h265Configuration)
            {
                answer.Set(name, offer.Get(name));
            }

            var offerLevelId = offer.Get(H265_LEVEL_ID);
            var ourLevelId = answer.Get(H265_LEVEL_ID);

            if (!TryParseInteger(offerLevelId, H265_DEFAULT_LEVEL_ID, out var offerLevel))
            {
                // An offered level that can't be read: the offer's, and our max-recv-level-id can't be checked against it.
                answer.Set(H265_LEVEL_ID, offerLevelId);
                answer.Set(H265_MAX_RECV_LEVEL_ID, null);
                return;
            }

            // level-id can be lower than the offer's, not higher (RFC 7798 section 7.2.2).
            if (ourLevelId == null || !TryParseInteger(ourLevelId, H265_DEFAULT_LEVEL_ID, out var ourLevel) || ourLevel >= offerLevel)
            {
                answer.Set(H265_LEVEL_ID, offerLevelId);
                ourLevel = offerLevel;
            }

            // Nor can the highest level, which max-recv-level-id says when it's there (RFC 7798 section 7.1).
            var ourMaxRecvLevelId = answer.Get(H265_MAX_RECV_LEVEL_ID);
            if (ourMaxRecvLevelId != null)
            {
                var offerHighest = TryParseInteger(offer.Get(H265_MAX_RECV_LEVEL_ID), 0, out var offerMaxRecvLevel)
                    ? Math.Max(offerLevel, offerMaxRecvLevel)
                    : offerLevel;

                if (!TryParseInteger(ourMaxRecvLevelId, 0, out var ourMaxRecvLevel) || ourMaxRecvLevel > offerHighest)
                {
                    // max-recv-level-id has to be above level-id when it's there.
                    answer.Set(H265_MAX_RECV_LEVEL_ID, offerHighest > ourLevel ? offerHighest.ToString(CultureInfo.InvariantCulture) : null);
                }
            }
        }

        private static int GetH264PacketizationMode(FmtpParameters parameters) => GetInteger(parameters, H264_PACKETIZATION_MODE, 0);

        /// <summary>
        /// The profile part of profile-level-id: profile_idc and profile-iop, less constraint_set3_flag for
        /// Baseline, Main and Extended, where it's part of the level (RFC 6184 section 8.2.2).
        /// </summary>
        private static string GetH264Profile(FmtpParameters parameters)
        {
            var profileLevelId = parameters.Get(H264_PROFILE_LEVEL_ID) ?? H264_DEFAULT_PROFILE_LEVEL_ID;

            if (TryParseH264ProfileLevelId(profileLevelId, out var profileIdc, out var profileIop, out _))
            {
                if (IsH264LevelInProfileIop(profileIdc))
                {
                    profileIop &= ~0x10;
                }

                return ((profileIdc << 8) | profileIop).ToString("x4", CultureInfo.InvariantCulture);
            }

            return profileLevelId.ToLowerInvariant();
        }

        private static bool TryParseH264ProfileLevelId(string profileLevelId, out int profileIdc, out int profileIop, out int levelRank)
        {
            profileIdc = 0;
            profileIop = 0;
            levelRank = 0;

            if (profileLevelId == null || profileLevelId.Length != 6 ||
                !int.TryParse(profileLevelId, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            profileIdc = value >> 16;
            profileIop = (value >> 8) & 0xff;
            var levelIdc = value & 0xff;

            levelRank = levelIdc == 9 || (levelIdc == 11 && IsH264LevelInProfileIop(profileIdc) && (profileIop & 0x10) != 0)
                ? H264_LEVEL_1B_RANK
                : levelIdc * 2;

            return true;
        }

        /// <summary>
        /// The offer's profile with another level: level_idc, and for Baseline, Main and Extended
        /// constraint_set3_flag where it says level 1b (RFC 6184 section 8.2.2).
        /// </summary>
        private static string FormatH264ProfileLevelId(int profileIdc, int profileIop, int offerLevelRank, int levelRank)
        {
            int levelIdc;

            if (levelRank == H264_LEVEL_1B_RANK)
            {
                if (IsH264LevelInProfileIop(profileIdc))
                {
                    levelIdc = 11;
                    profileIop |= 0x10;
                }
                else
                {
                    levelIdc = 9;
                }
            }
            else
            {
                levelIdc = levelRank / 2;

                if (IsH264LevelInProfileIop(profileIdc) && offerLevelRank == H264_LEVEL_1B_RANK)
                {
                    profileIop &= ~0x10;
                }
            }

            return ((profileIdc << 16) | (profileIop << 8) | levelIdc).ToString("x6", CultureInfo.InvariantCulture);
        }

        private static bool IsH264LevelInProfileIop(int profileIdc) => profileIdc == 66 || profileIdc == 77 || profileIdc == 88;

        /// <summary>
        /// An H.265 configuration parameter in a form that compares, with its default when it's left out
        /// (RFC 7798 section 7.1).
        /// </summary>
        private static string GetH265Configuration(FmtpParameters parameters, string name)
        {
            var value = parameters.Get(name);

            switch (name)
            {
                case "interop-constraints":
                    // progressive_source_flag, non_packed_constraint_flag and frame_only_constraint_flag.
                    return GetHex(value ?? "b00000000000");

                case "profile-compatibility-indicator":
                    // The flag of profile-id's profile.
                    return value != null
                        ? GetHex(value)
                        : (0x80000000u >> (GetInteger(parameters, H265_PROFILE_ID, 1) & 31)).ToString("x", CultureInfo.InvariantCulture);

                case "tx-mode":
                    return (value ?? "SRST").Trim().ToUpperInvariant();

                default:
                    // profile-space, profile-id (Main) and tier-flag.
                    return GetInteger(parameters, name, name == H265_PROFILE_ID ? 1 : 0).ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string GetHex(string value) =>
            ulong.TryParse(value.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number)
                ? number.ToString("x", CultureInfo.InvariantCulture)
                : value.Trim().ToLowerInvariant();

        private static int GetInteger(FmtpParameters parameters, string name, int defaultValue) =>
            TryParseInteger(parameters.Get(name), defaultValue, out var value) ? value : -1;

        private static bool TryParseInteger(string value, int defaultValue, out int result)
        {
            if (value == null)
            {
                result = defaultValue;
                return true;
            }

            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        }

        private static bool IsOne(string value) => value == "1";

        /// <summary>
        /// An fmtp's parameters in order: "name=value" separated by semicolons.
        /// </summary>
        private sealed class FmtpParameters
        {
            private readonly List<KeyValuePair<string, string>> _parameters = new List<KeyValuePair<string, string>>();

            public static FmtpParameters Parse(string fmtp)
            {
                var parameters = new FmtpParameters();

                if (!string.IsNullOrWhiteSpace(fmtp))
                {
                    foreach (var part in fmtp.Split(';'))
                    {
                        var pair = part.Trim();
                        if (pair.Length == 0)
                        {
                            continue;
                        }

                        var equals = pair.IndexOf('=');
                        parameters._parameters.Add(equals < 0
                            ? new KeyValuePair<string, string>(pair, null)
                            : new KeyValuePair<string, string>(pair.Substring(0, equals).Trim(), pair.Substring(equals + 1).Trim()));
                    }
                }

                return parameters;
            }

            /// <summary>
            /// A parameter's value, or null when it isn't there.
            /// </summary>
            public string Get(string name)
            {
                foreach (var parameter in _parameters)
                {
                    if (string.Equals(parameter.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return parameter.Value;
                    }
                }

                return null;
            }

            /// <summary>
            /// Sets a parameter where it is, or at the end when it isn't there. A null value removes it.
            /// </summary>
            public void Set(string name, string value)
            {
                var index = _parameters.FindIndex(parameter => string.Equals(parameter.Key, name, StringComparison.OrdinalIgnoreCase));

                if (value == null)
                {
                    _parameters.RemoveAll(parameter => string.Equals(parameter.Key, name, StringComparison.OrdinalIgnoreCase));
                }
                else if (index < 0)
                {
                    _parameters.Add(new KeyValuePair<string, string>(name, value));
                }
                else
                {
                    _parameters[index] = new KeyValuePair<string, string>(_parameters[index].Key, value);
                }
            }

            /// <summary>
            /// The fmtp, or null when there are no parameters.
            /// </summary>
            public override string ToString()
            {
                if (_parameters.Count == 0)
                {
                    return null;
                }

                var builder = new StringBuilder();
                foreach (var parameter in _parameters)
                {
                    if (builder.Length > 0)
                    {
                        builder.Append(';');
                    }

                    builder.Append(parameter.Key);
                    if (parameter.Value != null)
                    {
                        builder.Append('=').Append(parameter.Value);
                    }
                }

                return builder.ToString();
            }
        }
    }
}
