//-----------------------------------------------------------------------------
// Filename: SessionState.cs
//
// Description: A detailed picture of an RTPSession's media streams, to check
// that a remote description that fails changes nothing (S1 in section 1.6 of
// docs/sdp-negotiation-refactor.md; step 3 makes it hold). It goes further than
// the golden transcripts' snapshot: it notes which objects the session holds
// (tracks, format lists, SRTP handler and keys, security context, FEC encoder,
// RTCP session), so one replaced by an equal-looking one still counts as a change.
// RTCPeerConnection's own state (its signalling state and remote description) is
// left out: that's step 6.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using SIPSorcery.Cli.Commands.Sdp;

namespace SIPSorcery.Net.UnitTests.Golden
{
    internal static class SessionState
    {
        /// <summary>
        /// Names objects by the order they were first seen, so two captures that share one can tell
        /// the same object from an equal one.
        /// </summary>
        public sealed class ObjectIds
        {
            private readonly Dictionary<object, int> _ids = new Dictionary<object, int>(new ReferenceComparer());

            public string Of(object obj)
            {
                if (obj == null)
                {
                    return "null";
                }

                if (!_ids.TryGetValue(obj, out var id))
                {
                    id = _ids.Count + 1;
                    _ids.Add(obj, id);
                }

                return "#" + id;
            }

            private sealed class ReferenceComparer : IEqualityComparer<object>
            {
                public new bool Equals(object x, object y) => ReferenceEquals(x, y);

                public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
            }
        }

        public static string Capture(RTPSession session, ObjectIds ids)
        {
            var builder = new StringBuilder();

            builder.Append("remote description ").Append(ids.Of(session.RemoteDescription))
                .Append(", renegotiation needed ").Append(session.RequireRenegotiation).Append('\n');

            Append(builder, ids, "audio", session.AudioStreamList);
            Append(builder, ids, "video", session.VideoStreamList);
            Append(builder, ids, "text", session.TextStreamList);

            return builder.ToString();
        }

        private static void Append<T>(StringBuilder builder, ObjectIds ids, string kind, List<T> streams) where T : MediaStream
        {
            for (int i = 0; i < streams.Count; i++)
            {
                var stream = streams[i];
                builder.Append(kind).Append('[').Append(i).Append("] ").Append(ids.Of(stream))
                    .Append(" mid ").Append(stream.MediaID ?? "none").Append('\n');

                AppendTrack(builder, ids, "local", stream.LocalTrack);
                AppendTrack(builder, ids, "remote", stream.RemoteTrack);

                builder.Append("  events: negotiated ").Append(stream.NegotiatedRtpEventPayloadID)
                    .Append(", offered ").Append(stream.OfferedRtpEventPayloadID).Append('\n');

                builder.Append("  destination ").Append(stream.DestinationEndPoint?.ToString() ?? "none")
                    .Append(", control ").Append(stream.ControlDestinationEndPoint?.ToString() ?? "none").Append('\n');

                var srtp = stream.CurrentSrtpHandler;
                builder.Append("  sdes: plain agreed ").Append(stream.IsPlainRtpAgreed)
                    .Append(", secure profile ").Append(stream.UsesSecureProfile)
                    .Append(", handler ").Append(ids.Of(srtp));

                if (srtp != null)
                {
                    builder.Append(" complete ").Append(srtp.IsNegotiationComplete)
                        .Append(" ours ").Append(ids.Of(srtp.LocalSecurityDescriptions))
                        .Append(" chosen ").Append(ids.Of(srtp.LocalSecurityDescription))
                        .Append('/').Append(ids.Of(srtp.RemoteSecurityDescription));
                }

                builder.Append(", context ").Append(ids.Of(stream.GetSecurityContext())).Append('\n');

                builder.Append("  fec ").Append(ids.Of(stream.FecEncoder))
                    .Append(", rtcp ").Append(ids.Of(stream.RtcpSession))
                    .Append(stream.RtcpSession == null ? string.Empty : stream.RtcpSession.IsClosed ? " closed" : " open").Append('\n');
            }
        }

        private static void AppendTrack(StringBuilder builder, ObjectIds ids, string name, MediaStreamTrack track)
        {
            builder.Append("  ").Append(name).Append(' ').Append(ids.Of(track));

            if (track != null)
            {
                builder.Append(' ').Append(track.StreamStatus)
                    .Append(" (before answer ").Append(track.StreamStatusBeforeAnswer?.ToString() ?? "none").Append(')')
                    .Append(", formats ").Append(ids.Of(track.Capabilities)).Append(' ').Append(SdpTranscript.FormatList(track.Capabilities))
                    .Append(", supported ").Append(ids.Of(track.SupportedCapabilities));
            }

            builder.Append('\n');
        }
    }
}
