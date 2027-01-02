//-----------------------------------------------------------------------------
// Filename: SDPMediaAnnouncement.cs
//
// Description: 
//
// Remarks:
// 
// An example of an "application" type media writer use is negotiating
// SCTP-over-DTLS which acts as the transport for WebRTC data channels.
// https://tools.ietf.org/html/rfc8841
// "Session Description Protocol (SDP) Offer/Answer Procedures for Stream
// Control Transmission Protocol (SCTP) over Datagram Transport Layer
// Security (DTLS) Transport"
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// Jacek Dzija
// Mateusz Greczek
//
// History:
// ??	Aaron Clauson	Created, Hobart, Australia.
// rj2: add SDPSecurityDescription parser
// 30 Mar 2021 Jacek Dzija,Mateusz Greczek Added MSRP
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    /// <summary>
    /// An attribute used to defined additional properties about
    /// a media source and the relationship between them.
    /// As specified in RFC5576, https://tools.ietf.org/html/rfc5576.
    /// </summary>
    public class SDPSsrcAttribute
    {
        public const string MEDIA_CNAME_ATTRIBUE_PREFIX = "cname";

        public uint SSRC { get; set; }

        public string Cname { get; set; }

        public string GroupID { get; set; }

        /// <summary>
        /// Default constructor.
        /// </summary>
        /// <param name="ssrc">The SSRC that should match an RTP stream.</param>
        /// <param name="cname">Optional. The CNAME value to use in RTCP SDES sections.</param>
        /// <param name="groupID">Optional. If this "ssrc" attribute is part of a 
        /// group this is the group ID.</param>
        public SDPSsrcAttribute(uint ssrc, string cname, string groupID)
        {
            SSRC = ssrc;
            Cname = cname;
            GroupID = groupID;
        }
    }

    public class SDPMediaAnnouncement
    {
        public const string MEDIA_EXTENSION_MAP_ATTRIBUE_NAME = "extmap";
        public const string MEDIA_EXTENSION_MAP_ATTRIBUE_PREFIX = "a=" + MEDIA_EXTENSION_MAP_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_ATTRIBUTE_NAME = "rtpmap";
        public const string MEDIA_FORMAT_ATTRIBUTE_PREFIX = "a=" + MEDIA_FORMAT_ATTRIBUTE_NAME + ":";
        public const string MEDIA_FORMAT_FEEDBACK_NAME = "rtcp-fb";
        public const string MEDIA_FORMAT_FEEDBACK_PREFIX = "a=" + MEDIA_FORMAT_FEEDBACK_NAME + ":";
        public const string MEDIA_FORMAT_PARAMETERS_ATTRIBUE_NAME = "fmtp";
        public const string MEDIA_FORMAT_PARAMETERS_ATTRIBUE_PREFIX = "a=" + MEDIA_FORMAT_PARAMETERS_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_SSRC_ATTRIBUE_NAME = "ssrc";
        public const string MEDIA_FORMAT_SSRC_ATTRIBUE_PREFIX = "a=" + MEDIA_FORMAT_SSRC_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_SSRC_GROUP_ATTRIBUE_NAME = "ssrc-group";
        public const string MEDIA_FORMAT_SSRC_GROUP_ATTRIBUE_PREFIX = "a=" + MEDIA_FORMAT_SSRC_GROUP_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_SCTP_MAP_ATTRIBUE_NAME = "sctpmap";
        public const string MEDIA_FORMAT_SCTP_MAP_ATTRIBUE_PREFIX = "a=" + MEDIA_FORMAT_SCTP_MAP_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_SCTP_PORT_ATTRIBUE_NAME = "sctp-port";
        public const string MEDIA_FORMAT_SCTP_PORT_ATTRIBUE_PREFIX = "a=" + MEDIA_FORMAT_SCTP_PORT_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_MAX_MESSAGE_SIZE_ATTRIBUE_NAME = "max-message-size";
        public const string MEDIA_FORMAT_MAX_MESSAGE_SIZE_ATTRIBUE_PREFIX = "a=" + MEDIA_FORMAT_MAX_MESSAGE_SIZE_ATTRIBUE_NAME + ":";
        public const string MEDIA_FORMAT_PATH_MSRP_NAME = "path";
        public const string MEDIA_FORMAT_PATH_MSRP_SCHEME = "msrp";
        public const string MEDIA_FORMAT_PATH_MSRP_PREFIX = "a=" + MEDIA_FORMAT_PATH_MSRP_NAME + ":" + MEDIA_FORMAT_PATH_MSRP_SCHEME + ":";
        public const string MEDIA_FORMAT_PATH_ACCEPT_TYPES_NAME = "accept-types";
        public const string MEDIA_FORMAT_PATH_ACCEPT_TYPES_PREFIX = "a=" + MEDIA_FORMAT_PATH_ACCEPT_TYPES_NAME + ":";
        public const string TIAS_BANDWIDTH_ATTRIBUE_NAME = "TIAS";
        public const string TIAS_BANDWIDTH_ATTRIBUE_PREFIX = "b=" + TIAS_BANDWIDTH_ATTRIBUE_NAME + ":";

        public const MediaStreamStatusEnum DEFAULT_STREAM_STATUS = MediaStreamStatusEnum.SendRecv;

        public const string m_CRLF = "\r\n";

        private static readonly ILogger logger = LogFactory.CreateLogger<SDPMediaAnnouncement>();

        public SDPConnectionInformation Connection;

        // Media Announcement fields.
        public SDPMediaTypesEnum Media = SDPMediaTypesEnum.audio;   // Media type for the stream.
        public int Port;                        // For UDP transports should be in the range 1024 to 65535 and for RTP compliance should be even (only even ports used for data).
        /// <summary>
        /// Gets or sets the number of consecutive ports specified for the media stream in the SDP.
        /// When the SDP media line includes a port range (e.g., "30000/2"), this property holds the count of ports.
        /// Typically, a value of 2 indicates that two ports are allocated: one for RTP and the following port for RTCP.
        /// </summary>
        public int PortCount { get; set; }
        public string Transport = "RTP/AVP";    // Defined types RTP/AVP (RTP Audio Visual Profile) and udp.
        public string IceUfrag;                 // If ICE is being used the username for the STUN requests.
        public string IcePwd;                   // If ICE is being used the password for the STUN requests.
        public string IceOptions;               // Optional attribute to specify support ICE options, e.g. "trickle".
        public bool IceEndOfCandidates;         // If ICE candidate trickling is being used this needs to be set if all candidates have been gathered.
        public IceRolesEnum? IceRole = null;
        public string DtlsFingerprint;          // If DTLS handshake is being used this is the fingerprint or our DTLS certificate.
        public int MLineIndex = 0;

        /// <summary>
        /// If being used in a bundle this the ID for the announcement.
        /// Example: a=mid:audio or a=mid:video.
        /// </summary>
        public string MediaID;

        /// <summary>
        /// The media type of a received m= line that <see cref="SDPMediaTypesEnum"/> has no value for, e.g. "foo"
        /// in "m=foo 49170 RTP/AVP 0". <see cref="Media"/> is invalid for one. The m= line is written with it, so
        /// that an answer can reject the line as it was offered.
        /// </summary>
        internal string UnknownMediaType;

        /// <summary>
        /// The format list of a received m= line as it was given, e.g. "0 8 101" in "m=audio 49170 RTP/AVP 0 8 101".
        /// Only some media types keep their formats, so this is what an answer rejecting the line lists.
        /// </summary>
        internal string ReceivedFormatList;

        /// <summary>
        /// For an answer's m= line that rejects an offered one, the offer's first format, written in place of this
        /// announcement's formats, and its rtpmap if it's known.
        /// </summary>
        private string _rejectedFormat;
        private string _rejectedFormatRtpmap;

        /// <summary>
        /// The "ssrc" attributes group ID as specified in RFC5576.
        /// </summary>
        public string SsrcGroupID;

        /// <summary>
        /// The "sctpmap" attribute defined in https://tools.ietf.org/html/draft-ietf-mmusic-sctp-sdp-26 for
        /// use in WebRTC data channels.
        /// </summary>
        public string SctpMap;

        /// <summary>
        /// The "sctp-port" attribute defined in https://tools.ietf.org/html/draft-ietf-mmusic-sctp-sdp-26 for
        /// use in WebRTC data channels.
        /// </summary>
        public ushort? SctpPort = null;

        /// <summary>
        /// The "max-message-size" attribute defined in https://tools.ietf.org/html/draft-ietf-mmusic-sctp-sdp-26 for
        /// use in WebRTC data channels.
        /// </summary>
        public long MaxMessageSize = 0;

        /// <summary>
        /// Set by the SDP parser when the announcement had an "a=max-message-size" attribute. It tells an absent
        /// attribute, which means 64 KiB, apart from a value of 0, which means no limit (RFC 8841 Section 6).
        /// </summary>
        internal bool HasMaxMessageSizeAttribute;

        /// <summary>
        /// If the RFC5576 is being used this is the list of "ssrc" attributes
        /// supplied.
        /// </summary>
        public List<SDPSsrcAttribute> SsrcAttributes = new List<SDPSsrcAttribute>();

        /// <summary>
        /// Optional Transport Independent Application Specific Maximum (TIAS) bandwidth.
        /// </summary>
        public uint TIASBandwidth = 0;

        public List<string> BandwidthAttributes = new List<string>();

        /// <summary>
        /// In media definitions, "i=" fields are primarily intended for labelling media streams https://tools.ietf.org/html/rfc4566#page-12
        /// </summary>
        public string MediaDescription;

        /// <summary>
        ///  For AVP these will normally be a media payload type as defined in the RTP Audio/Video Profile.
        /// </summary>
        public Dictionary<int, SDPAudioVideoMediaFormat> MediaFormats = new Dictionary<int, SDPAudioVideoMediaFormat>();

        /// <summary>
        ///  a=extmap - Mapping for RTP header extensions
        /// </summary>
        public Dictionary<int, RTPHeaderExtension> HeaderExtensions = new Dictionary<int, RTPHeaderExtension>();

        /// <summary>
        ///  For AVP these will normally be a media payload type as defined in the RTP Audio/Video Profile.
        /// </summary>
        public SDPMessageMediaFormat MessageMediaFormat = new SDPMessageMediaFormat();

        /// <summary>
        /// List of media formats for "application media announcements. Application media announcements have different
        /// semantics to audio/video announcements. They can also use aribtrary strings as the format ID.
        /// </summary>
        public Dictionary<string, SDPApplicationMediaFormat> ApplicationMediaFormats = new Dictionary<string, SDPApplicationMediaFormat>();

        public List<string> ExtraMediaAttributes = new List<string>();          // Attributes that were not recognised.
        public List<SDPSecurityDescription> SecurityDescriptions = new List<SDPSecurityDescription>(); //2018-12-21 rj2: add a=crypto parsing etc.
        public List<string> IceCandidates;

        /// <summary>
        /// The stream status of this media announcement.
        /// </summary>
        public MediaStreamStatusEnum? MediaStreamStatus { get; set; }

        public SDPMediaAnnouncement()
        { }

        public SDPMediaAnnouncement(int port)
        {
            Port = port;
        }

        public SDPMediaAnnouncement(SDPConnectionInformation connection)
        {
            Connection = connection;
        }

        public SDPMediaAnnouncement(SDPMediaTypesEnum mediaType, int port, List<SDPAudioVideoMediaFormat> mediaFormats)
        {
            Media = mediaType;
            Port = port;
            MediaStreamStatus = DEFAULT_STREAM_STATUS;

            if (mediaFormats != null)
            {
                foreach (var fmt in mediaFormats)
                {
                    if (!MediaFormats.ContainsKey(fmt.ID))
                    {
                        MediaFormats.Add(fmt.ID, fmt);
                    }
                }
            }
        }

        public SDPMediaAnnouncement(SDPMediaTypesEnum mediaType, int port, List<SDPApplicationMediaFormat> appMediaFormats)
        {
            Media = mediaType;
            Port = port;

            if (appMediaFormats != null)
            {
                foreach (var fmt in appMediaFormats)
                {
                    if (!ApplicationMediaFormats.ContainsKey(fmt.ID))
                    {
                        ApplicationMediaFormats.Add(fmt.ID, fmt);
                    }
                }
            }
        }

        public SDPMediaAnnouncement(SDPMediaTypesEnum mediaType, SDPConnectionInformation connection, int port, SDPMessageMediaFormat messageMediaFormat)
        {
            Media = mediaType;
            Port = port;
            Connection = connection;

            MessageMediaFormat = messageMediaFormat;
        }

        public void ParseMediaFormats(string formatList) => ParseMediaFormats(formatList.AsSpan());

        public void ParseMediaFormats(ReadOnlySpan<char> formatList)
        {
            if (formatList.IsWhiteSpace())
            {
                return;
            }

            if (Media is not (SDPMediaTypesEnum.application or SDPMediaTypesEnum.message))
            {
                // Every format takes at least one character and a separator, which bounds how many there can be.
                ReserveParsedFormatOrder((formatList.Length + 1) / 2);
            }

            foreach (var formatIDRange in formatList.SplitAny())
            {
                var formatIDSpan = formatList[formatIDRange];

                if (Media == SDPMediaTypesEnum.application)
                {
                    // A format listed twice is kept once, as the audio and video ones are.
                    var formatID = formatIDSpan.ToString();
                    if (!ApplicationMediaFormats.ContainsKey(formatID))
                    {
                        ApplicationMediaFormats.Add(formatID, new SDPApplicationMediaFormat(formatID));
                    }
                }
                else if (Media == SDPMediaTypesEnum.message)
                {
                    //TODO
                }
                else
                {
                    if (!int.TryParse(formatIDSpan, out var id))
                    {
                        continue;
                    }

                    _parsedFormatOrder[_parsedFormatOrderCount++] = id;

                    // The range check is cheaper than the lookup and rejects every dynamic payload type, which is
                    // most of the formats a WebRTC offer lists, so it runs first.
                    if (id < SDPAudioVideoMediaFormat.DYNAMIC_ID_MIN
                        && !MediaFormats.ContainsKey(id))
                    {
                        if (SDPAudioVideoMediaFormat.IsWellKnownFormat(id))
                        {
                            MediaFormats.Add(id, new SDPAudioVideoMediaFormat((SDPWellKnownMediaFormatsEnum)id));
                        }
                        else
                        {
                            // Endpoints routinely list static payload types the library doesn't know (e.g. ones
                            // in RFC 3551's unassigned range). Dropping them is the correct handling and needs
                            // no action, so this is debug detail rather than a warning.
                            logger.LogSdpExcludingUnrecognisedWellKnownFormat(id);
                        }
                    }
                }
            }
        }

        public override string ToString()
        {
            var builder = new StringBuilder();
            WriteString(builder);
            return builder.ToString();
        }

        public void WriteString(StringBuilder builder)
        {
            builder
                .Append("m=")
                .Append(Media == SDPMediaTypesEnum.invalid && UnknownMediaType != null ? UnknownMediaType : GetMediaTypeName(Media))
                .Append(' ')
                .Append(Port)
                .Append(' ')
                .Append(Transport)
                .Append(' ');
            WriteFormatListString(builder);
            builder.Append(m_CRLF);

            if (!string.IsNullOrWhiteSpace(MediaDescription))
            {
                builder.Append("i=").Append(MediaDescription).Append(m_CRLF);
            }

            if (Connection != null)
            {
                Connection.WriteString(builder);
            }

            if (TIASBandwidth > 0)
            {
                builder.Append(TIAS_BANDWIDTH_ATTRIBUE_PREFIX).Append(TIASBandwidth).Append(m_CRLF);
            }

            foreach (var bandwidthAttribute in BandwidthAttributes)
            {
                builder.Append("b=").Append(bandwidthAttribute).Append(m_CRLF);
            }

            if (!string.IsNullOrWhiteSpace(IceUfrag))
            {
                builder.Append("a=" + SDP.ICE_UFRAG_ATTRIBUTE_PREFIX + ":").Append(IceUfrag).Append(m_CRLF);
            }

            if (!string.IsNullOrWhiteSpace(IcePwd))
            {
                builder.Append("a=" + SDP.ICE_PWD_ATTRIBUTE_PREFIX + ":").Append(IcePwd).Append(m_CRLF);
            }

            if (!string.IsNullOrWhiteSpace(DtlsFingerprint))
            {
                builder.Append("a=" + SDP.DTLS_FINGERPRINT_ATTRIBUTE_PREFIX + ":").Append(DtlsFingerprint).Append(m_CRLF);
            }

            if (IceRole is { } iceRole)
            {
                builder.Append("a=" + SDP.ICE_SETUP_ATTRIBUTE_PREFIX + ":").Append(GetIceRoleName(iceRole)).Append(m_CRLF);
            }

            if (IceCandidates?.Count > 0)
            {
                foreach (var candidate in IceCandidates)
                {
                    builder.Append("a=" + SDP.ICE_CANDIDATE_ATTRIBUTE_PREFIX + ":").Append(candidate).Append(m_CRLF);
                }
            }

            if (IceOptions != null)
            {
                builder.Append("a=" + SDP.ICE_OPTIONS + ":").Append(IceOptions).Append(m_CRLF);
            }

            if (IceEndOfCandidates)
            {
                builder.Append("a=" + SDP.END_ICE_CANDIDATES_ATTRIBUTE).Append(m_CRLF);
            }

            if (!string.IsNullOrWhiteSpace(MediaID))
            {
                builder.Append("a=" + SDP.MEDIA_ID_ATTRIBUTE_PREFIX + ":").Append(MediaID).Append(m_CRLF);
            }

            WriteFormatListAttributesString(builder);

            foreach (var headerExtension in HeaderExtensions)
            {
                builder.Append(MEDIA_EXTENSION_MAP_ATTRIBUE_PREFIX).Append(headerExtension.Value.Id).Append(' ')
                    .Append(headerExtension.Value.Uri).Append(m_CRLF);
            }

            foreach (var extra in ExtraMediaAttributes)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                {
                    builder.Append(extra).Append(m_CRLF);
                }
            }

            foreach (var desc in this.SecurityDescriptions)
            {
                if (desc.WriteString(builder))
                {
                    builder.Append(m_CRLF);
                }
            }

            if (MediaStreamStatus != null)
            {
                builder.Append(MediaStreamStatusType.GetAttributeForMediaStreamStatus(MediaStreamStatus.Value)).Append(m_CRLF);
            }

            if (SsrcGroupID != null && SsrcAttributes.Count > 0)
            {
                builder.Append(MEDIA_FORMAT_SSRC_GROUP_ATTRIBUE_PREFIX).Append(SsrcGroupID);
                foreach (var ssrcAttr in SsrcAttributes)
                {
                    builder.Append(' ').Append(ssrcAttr.SSRC);
                }
                builder.Append(m_CRLF);
            }

            if (SsrcAttributes.Count > 0)
            {
                foreach (var ssrcAttr in SsrcAttributes)
                {
                    if (!string.IsNullOrWhiteSpace(ssrcAttr.Cname))
                    {
                        builder.Append(MEDIA_FORMAT_SSRC_ATTRIBUE_PREFIX).Append(ssrcAttr.SSRC).Append(' ')
                            .Append(SDPSsrcAttribute.MEDIA_CNAME_ATTRIBUE_PREFIX).Append(':').Append(ssrcAttr.Cname).Append(m_CRLF);
                    }
                    else
                    {
                        builder.Append(MEDIA_FORMAT_SSRC_ATTRIBUE_PREFIX).Append(ssrcAttr.SSRC).Append(m_CRLF);
                    }
                }
            }

            // If the "sctpmap" attribute is set, use it instead of the separate "sctpport" and "max-message-size"
            // attributes. They both contain the same information. The "sctpmap" is the legacy attribute and if
            // an application sets it then it's likely to be for a specific reason.
            if (SctpMap != null)
            {
                builder.Append(MEDIA_FORMAT_SCTP_MAP_ATTRIBUE_PREFIX).Append(SctpMap).Append(m_CRLF);
            }
            else
            {
                if (SctpPort != null)
                {
                    builder.Append(MEDIA_FORMAT_SCTP_PORT_ATTRIBUE_PREFIX).Append(SctpPort).Append(m_CRLF);
                }

                if (MaxMessageSize != 0)
                {
                    builder.Append(MEDIA_FORMAT_MAX_MESSAGE_SIZE_ATTRIBUE_PREFIX).Append(MaxMessageSize).Append(m_CRLF);
                }
            }

            // TODO: use https://www.nuget.org/packages/NetEscapades.EnumGenerators
            static string GetMediaTypeName(SDPMediaTypesEnum media) => media switch
            {
                SDPMediaTypesEnum.invalid => nameof(SDPMediaTypesEnum.invalid),
                SDPMediaTypesEnum.audio => nameof(SDPMediaTypesEnum.audio),
                SDPMediaTypesEnum.video => nameof(SDPMediaTypesEnum.video),
                SDPMediaTypesEnum.application => nameof(SDPMediaTypesEnum.application),
                SDPMediaTypesEnum.data => nameof(SDPMediaTypesEnum.data),
                SDPMediaTypesEnum.control => nameof(SDPMediaTypesEnum.control),
                SDPMediaTypesEnum.image => nameof(SDPMediaTypesEnum.image),
                SDPMediaTypesEnum.message => nameof(SDPMediaTypesEnum.message),
                SDPMediaTypesEnum.text => nameof(SDPMediaTypesEnum.text),
                _ => media.ToString()
            };

            // TODO: use https://www.nuget.org/packages/NetEscapades.EnumGenerators
            static string GetIceRoleName(IceRolesEnum iceRole) => iceRole switch
            {
                IceRolesEnum.actpass => nameof(IceRolesEnum.actpass),
                IceRolesEnum.passive => nameof(IceRolesEnum.passive),
                IceRolesEnum.active => nameof(IceRolesEnum.active),
                _ => iceRole.ToString()
            };
        }

        /// <summary>
        /// Creates the m= line an answer rejects an offered one with: the same media type and transport, port zero
        /// (RFC 3264 section 6), and the offer's first format with its rtpmap. A rejected line's formats are ignored,
        /// but it has to list one, and one is enough (sections 6 and 8.2).
        /// </summary>
        /// <param name="offered">The offer's m= line.</param>
        /// <returns>The answer's m= line.</returns>
        internal static SDPMediaAnnouncement CreateRejected(SDPMediaAnnouncement offered)
        {
            var formats = offered.ReceivedFormatList ?? offered.GetFormatListToString();
            var format = formats?.Split((char[])null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            string rtpmap = null;

            if (offered.Media == SDPMediaTypesEnum.application)
            {
                if (format != null && offered.ApplicationMediaFormats.TryGetValue(format, out var applicationFormat))
                {
                    rtpmap = applicationFormat.Rtpmap;
                }
            }
            else if (int.TryParse(format, out var payloadType) && offered.MediaFormats.TryGetValue(payloadType, out var mediaFormat))
            {
                rtpmap = mediaFormat.Rtpmap;
            }

            return new SDPMediaAnnouncement
            {
                Media = offered.Media,
                UnknownMediaType = offered.UnknownMediaType,
                Port = 0,
                Transport = offered.Transport,
                MLineIndex = offered.MLineIndex,
                MediaID = offered.MediaID,
                _rejectedFormat = format,
                _rejectedFormatRtpmap = rtpmap
            };
        }

        public string GetFormatListToString()
        {
            if (_rejectedFormat == null &&
                Media != SDPMediaTypesEnum.application &&
                Media != SDPMediaTypesEnum.message &&
                MediaFormats.Count == 0)
            {
                return null;
            }

            var builder = new StringBuilder();
            WriteFormatListString(builder);
            return builder.ToString();
        }

        public void WriteFormatListString(StringBuilder builder)
        {
            if (_rejectedFormat != null)
            {
                builder.Append(_rejectedFormat);
            }
            else if (Media == SDPMediaTypesEnum.application)
            {
                var writeSparator = false;
                foreach (var appFormat in ApplicationMediaFormats)
                {
                    if (writeSparator)
                    {
                        builder.Append(' ');
                    }
                    writeSparator = true;

                    builder.Append(appFormat.Key);
                }
            }
            else if (Media == SDPMediaTypesEnum.message)
            {
                builder.Append('*');
            }
            else
            {
                var writeSparator = false;
                foreach (var mediaFormat in MediaFormats)
                {
                    if (writeSparator)
                    {
                        builder.Append(' ');
                    }
                    writeSparator = true;

                    builder.Append(mediaFormat.Key);
                }
            }
        }

        public string GetFormatListAttributesToString()
        {
            if (_rejectedFormatRtpmap == null &&
                ((Media == SDPMediaTypesEnum.application && ApplicationMediaFormats.Count == 0) ||
                (Media != SDPMediaTypesEnum.application && Media != SDPMediaTypesEnum.message &&
                    (MediaFormats == null || MediaFormats.Count == 0))))
            {
                return null;
            }

            var builder = new StringBuilder();
            WriteFormatListAttributesString(builder);
            return builder.ToString();
        }

        public void WriteFormatListAttributesString(StringBuilder builder)
        {
            if (_rejectedFormat != null)
            {
                if (_rejectedFormatRtpmap != null)
                {
                    builder.Append(MEDIA_FORMAT_ATTRIBUTE_PREFIX).Append(_rejectedFormat).Append(' ')
                        .Append(_rejectedFormatRtpmap).Append(m_CRLF);
                }
            }
            else if (Media == SDPMediaTypesEnum.application)
            {
                foreach (var appFormat in ApplicationMediaFormats)
                {
                    if (appFormat.Value.Rtpmap != null)
                    {
                        builder.Append(MEDIA_FORMAT_ATTRIBUTE_PREFIX).Append(appFormat.Key).Append(' ')
                            .Append(appFormat.Value.Rtpmap).Append(m_CRLF);
                    }

                    if (appFormat.Value.Fmtp != null)
                    {
                        builder.Append(MEDIA_FORMAT_PARAMETERS_ATTRIBUE_PREFIX).Append(appFormat.Key).Append(' ')
                            .Append(appFormat.Value.Fmtp).Append(m_CRLF);
                    }
                }
            }
            else if (Media == SDPMediaTypesEnum.message)
            {
                var mediaFormat = MessageMediaFormat;
                var acceptTypes = mediaFormat.AcceptTypes;
                if (acceptTypes != null && acceptTypes.Count > 0)
                {
                    builder.Append(MEDIA_FORMAT_PATH_ACCEPT_TYPES_PREFIX);
                    foreach (var type in acceptTypes)
                    {
                        builder.Append(type).Append(' ');
                    }

                    builder.Append(m_CRLF);
                }

                // A received m= line can have no connection of its own, using the session's: the host is then the
                // one its path gave.
                var host = Connection?.ConnectionAddress ?? mediaFormat.IP;
                if (mediaFormat.Endpoint != null && host != null)
                {
                    builder.Append(MEDIA_FORMAT_PATH_MSRP_PREFIX).Append("//").Append(host).Append(':')
                        .Append(Port).Append('/').Append(mediaFormat.Endpoint).Append(m_CRLF);
                }
            }
            else
            {
                if (MediaFormats != null)
                {
                    foreach (var entry in MediaFormats)
                    {
                        var mediaFormat = entry.Value;
                        if (mediaFormat.Rtpmap == null)
                        {
                            // Well known media formats are not required to add an rtpmap but we do so any way as some SIP
                            // stacks don't work without it.
                            builder.Append(MEDIA_FORMAT_ATTRIBUTE_PREFIX).Append(mediaFormat.ID).Append(' ')
                                .Append(mediaFormat.Name()).Append('/').Append(mediaFormat.ClockRate()).Append(m_CRLF);
                        }
                        else
                        {
                            builder.Append(MEDIA_FORMAT_ATTRIBUTE_PREFIX).Append(mediaFormat.ID).Append(' ')
                                .Append(mediaFormat.Rtpmap).Append(m_CRLF);
                        }

                        // RTCP feedback (RFC 4585). Local video formats offer SDPAudioVideoMediaFormat.DefaultVideoRtcpFeedbackMessages,
                        // parsed formats carry what the remote party listed and negotiated formats the intersection of both.
                        // See also https://github.com/sipsorcery-org/sipsorcery/issues/1130.
                        if (mediaFormat.Kind == SDPMediaTypesEnum.video)
                        {
                            foreach (var rtcpFeedbackMessage in mediaFormat.SupportedRtcpFeedbackMessages)
                            {
                                builder.Append(MEDIA_FORMAT_FEEDBACK_PREFIX).Append(mediaFormat.ID).Append(' ')
                                    .Append(rtcpFeedbackMessage).Append(m_CRLF);
                            }
                        }

                        if (mediaFormat.Fmtp != null)
                        {
                            builder.Append(MEDIA_FORMAT_PARAMETERS_ATTRIBUE_PREFIX).Append(mediaFormat.ID).Append(' ')
                                .Append(mediaFormat.Fmtp).Append(m_CRLF);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// RTCP feedback attributes ("a=rtcp-fb:pt type") collected while parsing, in document order. They are
        /// applied to the media formats once the whole SDP has been parsed since they can appear before or after
        /// the matching rtpmap attribute. FormatID is null for the "*" wildcard and for payload types that are not
        /// numbers. Feedback is the normalised type, or null if it can never apply to a format. Line is the attribute
        /// to keep as an extra attribute if no format ends up with the payload type.
        /// </summary>
        private List<(int? FormatID, string Feedback, string Line)> _parsedRtcpFeedback;

        /// <summary>
        /// Records an "a=rtcp-fb" attribute found while parsing an SDP.
        /// </summary>
        internal void AddParsedRtcpFeedback(ReadOnlySpan<char> formatID, ReadOnlySpan<char> feedback, ReadOnlySpan<char> line)
        {
            int? id = null;
            string normalisedFeedback = null;
            string extraLine = null;

            if (formatID is "*")
            {
                normalisedFeedback = SDPAudioVideoMediaFormat.GetNormalisedRtcpFeedback(feedback);
            }
            else if (int.TryParse(formatID, out var parsedID))
            {
                id = parsedID;

                // Payload types match format IDs as text, so for example "096" never applies to format 96.
                if (formatID.SequenceEqual(parsedID.ToString().AsSpan()))
                {
                    normalisedFeedback = SDPAudioVideoMediaFormat.GetNormalisedRtcpFeedback(feedback);
                }

                // Formats are only ever added while parsing, so one that exists now will still exist when the
                // feedback is applied and the attribute will not be needed as an extra attribute.
                if (!MediaFormats.ContainsKey(parsedID))
                {
                    extraLine = line.ToString();
                }
                else if (normalisedFeedback is null)
                {
                    return;
                }
            }
            else
            {
                extraLine = line.ToString();
            }

            (_parsedRtcpFeedback ??= new List<(int?, string, string)>()).Add((id, normalisedFeedback, extraLine));
        }

        /// <summary>
        /// Called at the end of parsing. Every video format gets an explicit feedback list,
        /// empty if the remote party listed none for it, so parsed formats never pick up the local defaults.
        /// Attributes for payload types that have no matching format are kept as extra attributes so
        /// they still round trip.
        /// </summary>
        internal void ApplyParsedRtcpFeedback()
        {
            if (Media != SDPMediaTypesEnum.video)
            {
                return;
            }

            var parsed = _parsedRtcpFeedback;
            _parsedRtcpFeedback = null;

            // The IDs are copied since .NET Framework does not allow values to be replaced while enumerating.
            var ids = MediaFormats.Keys.ToArray();

            if (parsed is null)
            {
                foreach (var id in ids)
                {
                    MediaFormats[id] = MediaFormats[id].WithParsedRtcpFeedbackMessages(default);
                }

                return;
            }

            // Each format gets the feedback that applies to it in document order with case insensitive duplicates
            // removed, as WithUpdatedRtcpFeedbackMessages does, collected in a buffer shared by all the formats.
            // Rather than every format going through every attribute, the attributes for a payload type are sorted
            // by payload type and then position, so each format only goes through its own attributes, merged in
            // document order with the "*" ones.
            var keys = ArrayPool<long>.Shared.Rent(parsed.Count);
            var wildcards = ArrayPool<int>.Shared.Rent(parsed.Count);
            var buffer = ArrayPool<string>.Shared.Rent(parsed.Count);
            try
            {
                int keyCount = 0, wildcardCount = 0;
                for (var i = 0; i < parsed.Count; i++)
                {
                    var (formatID, feedback, _) = parsed[i];
                    if (feedback is null)
                    {
                        continue;
                    }

                    if (formatID is { } id)
                    {
                        // The payload type in the high half and the position in the low half, so negative payload
                        // types sort first and the attributes for a payload type keep their document order.
                        keys[keyCount++] = ((long)id << 32) | (uint)i;
                    }
                    else
                    {
                        wildcards[wildcardCount++] = i;
                    }
                }

                Array.Sort(keys, 0, keyCount);

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var id in ids)
                {
                    var k = Array.BinarySearch(keys, 0, keyCount, (long)id << 32);
                    k = k < 0 ? ~k : k;
                    var w = 0;
                    var count = 0;
                    while (true)
                    {
                        // The position of the format's next attribute or the next "*" one, whichever comes first.
                        var index = k < keyCount && keys[k] >> 32 == id ? (int)keys[k] : int.MaxValue;
                        if (w < wildcardCount && wildcards[w] < index)
                        {
                            index = wildcards[w++];
                        }
                        else if (index == int.MaxValue)
                        {
                            break;
                        }
                        else
                        {
                            k++;
                        }

                        var feedback = parsed[index].Feedback;
                        if (seen.Add(feedback))
                        {
                            buffer[count++] = feedback;
                        }
                    }

                    seen.Clear();
                    MediaFormats[id] = MediaFormats[id].WithParsedRtcpFeedbackMessages(buffer.AsSpan(0, count));
                }
            }
            finally
            {
                ArrayPool<long>.Shared.Return(keys);
                ArrayPool<int>.Shared.Return(wildcards);
                ArrayPool<string>.Shared.Return(buffer, clearArray: true);
            }

            foreach (var (formatID, _, line) in parsed)
            {
                if (line is not null && !(formatID is { } id && MediaFormats.ContainsKey(id)))
                {
                    AddExtra(line);
                }
            }
        }

        /// <summary>
        /// The payload types the media line lists, in its order, collected while parsing. Static payload types are
        /// added to the media formats when the media line is parsed but dynamic ones only when their rtpmap attribute
        /// is, so the formats are put back in the media line's order once the whole SDP has been parsed. Rented from
        /// the shared pool and returned by <see cref="ApplyParsedFormatOrder"/>.
        /// </summary>
        private int[] _parsedFormatOrder;
        private int _parsedFormatOrderCount;

        /// <summary>
        /// Makes room to record another <paramref name="additional"/> payload types from a media line.
        /// </summary>
        private void ReserveParsedFormatOrder(int additional)
        {
            var required = _parsedFormatOrderCount + additional;
            if (_parsedFormatOrder is { } current && current.Length >= required)
            {
                return;
            }

            var order = ArrayPool<int>.Shared.Rent(required);
            if (_parsedFormatOrder is { } previous)
            {
                Array.Copy(previous, order, _parsedFormatOrderCount);
                ArrayPool<int>.Shared.Return(previous);
            }

            _parsedFormatOrder = order;
        }

        /// <summary>
        /// Called at the end of parsing to put the media formats in the order the media line lists them, which is
        /// the order of preference (RFC 3264 section 5.1). Formats the media line does not list but that have an
        /// rtpmap attribute come after the listed ones, in the order they were parsed.
        /// </summary>
        internal void ApplyParsedFormatOrder()
        {
            var order = _parsedFormatOrder;
            if (order is null)
            {
                return;
            }

            var orderCount = _parsedFormatOrderCount;
            _parsedFormatOrder = null;
            _parsedFormatOrderCount = 0;

            try
            {
                if (MediaFormats.Count > 1)
                {
                    SortMediaFormats(order.AsSpan(0, orderCount));
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(order);
            }
        }

        /// <summary>
        /// Puts the media formats in the order of <paramref name="order"/>, with any it does not list last in
        /// their current order. Does nothing if they are already in that order.
        /// </summary>
        private void SortMediaFormats(ReadOnlySpan<int> order)
        {
            var count = MediaFormats.Count;
            var keys = ArrayPool<long>.Shared.Rent(count);
            var formats = ArrayPool<KeyValuePair<int, SDPAudioVideoMediaFormat>>.Shared.Rent(count);
            try
            {
                // Each format is ranked by where the order first lists it or, if it is not listed, after all the
                // listed ones by its current position. Ranks are unique, so the current position is packed in the
                // low half only to find the format again after sorting.
                var position = 0;
                var previousRank = -1;
                var inOrder = true;
                foreach (var entry in MediaFormats)
                {
                    var rank = order.IndexOf(entry.Key);
                    if (rank < 0)
                    {
                        rank = order.Length + position;
                    }

                    inOrder &= rank > previousRank;
                    previousRank = rank;
                    keys[position] = ((long)rank << 32) | (uint)position;
                    formats[position] = entry;
                    position++;
                }

                if (inOrder)
                {
                    return;
                }

                Array.Sort(keys, 0, count);

                // A dictionary with nothing removed since it was cleared enumerates in the order its entries were added.
                MediaFormats.Clear();
                for (var i = 0; i < count; i++)
                {
                    var entry = formats[(int)keys[i]];
                    MediaFormats.Add(entry.Key, entry.Value);
                }
            }
            finally
            {
                ArrayPool<long>.Shared.Return(keys);
                ArrayPool<KeyValuePair<int, SDPAudioVideoMediaFormat>>.Shared.Return(formats, clearArray: true);
            }
        }

        public void AddExtra(string attribute)
        {
            if (!string.IsNullOrWhiteSpace(attribute))
            {
                ExtraMediaAttributes.Add(attribute);
            }
        }

        /// <summary>
        /// Whether the m-line has a=rtcp-mux (RFC 5761 section 5.1.1).
        /// </summary>
        internal bool HasRtcpMux => ExtraMediaAttributes.Exists(x => x?.Trim() == RTCPeerConnection.RTCP_MUX_ATTRIBUTE);

        public bool HasCryptoLine(SDPSecurityDescription.CryptoSuites cryptoSuite)
        {
            if (this.SecurityDescriptions == null)
            {
                return false;
            }
            foreach (SDPSecurityDescription secdesc in this.SecurityDescriptions)
            {
                if (secdesc.CryptoSuite == cryptoSuite)
                {
                    return true;
                }
            }

            return false;
        }

        public SDPSecurityDescription GetCryptoLine(SDPSecurityDescription.CryptoSuites cryptoSuite)
        {
            if (this.SecurityDescriptions == null)
            {
                return null;
            }
            foreach (SDPSecurityDescription secdesc in this.SecurityDescriptions)
            {
                if (secdesc.CryptoSuite == cryptoSuite)
                {
                    return secdesc;
                }
            }

            return null;
        }

        public void AddCryptoLine(string crypto)
        {
            this.SecurityDescriptions.Add(SDPSecurityDescription.Parse(crypto));
        }

        public void AddCryptoLine(ReadOnlySpan<char> crypto)
        {
            this.SecurityDescriptions.Add(SDPSecurityDescription.Parse(crypto));
        }

        /// <summary>
        /// Attempts to locate a media format corresponding to telephone events. If available its 
        /// format ID is returned.
        /// </summary>
        /// <returns>If found the format ID for telephone events or -1 if not.</returns>
        public int GetTelephoneEventFormatID()
        {
            foreach (var mediaFormat in MediaFormats.Values)
            {
                if (mediaFormat.Name()?.StartsWith(SDP.TELEPHONE_EVENT_ATTRIBUTE) == true)
                {
                    return mediaFormat.ID;
                }
            }

            return -1;
        }
    }
}
