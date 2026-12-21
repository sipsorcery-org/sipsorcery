//-----------------------------------------------------------------------------
// Filename: MediaStream.Snapshot.cs
//
// Description: What a media stream puts in a session's snapshot that only the
// stream can see: the header extensions it writes, and how its media is secured.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;

namespace SIPSorcery.Net
{
    public partial class MediaStream
    {
#pragma warning disable SIPSORCERY002 // The snapshot is the library's own experimental API.

        /// <summary>
        /// How the stream's media is secured now, for <see cref="MediaStreamSnapshot.Security"/>.
        /// </summary>
        internal MediaStreamSecurity GetSecurityForSnapshot()
        {
            if (IsSecurityContextReady())
            {
                return MediaStreamSecurity.Srtp;
            }
            else if (RequiresSecureContext)
            {
                return MediaStreamSecurity.WaitingForKeys;
            }
            else
            {
                return RtpSessionConfig.UseSdpCryptoBestEffort && IsPlainRtpAgreed ? MediaStreamSecurity.PlainAgreed : MediaStreamSecurity.Plain;
            }
        }

        /// <summary>
        /// The header extensions the stream knows, for <see cref="MediaStreamSnapshot.HeaderExtensions"/>: the
        /// remote track's, the local track's, and the MID and transport-wide sequence number the stream writes
        /// from the remote description, each URI once, by ID. Changes nothing.
        /// </summary>
        internal List<HeaderExtensionSnapshot> GetHeaderExtensionsForSnapshot()
        {
            var extensions = new List<HeaderExtensionSnapshot>();

            HeaderExtensionSnapshot Get(string uri)
            {
                foreach (var extension in extensions)
                {
                    if (string.Equals(extension.Uri, uri, StringComparison.OrdinalIgnoreCase))
                    {
                        return extension;
                    }
                }

                var added = new HeaderExtensionSnapshot { Uri = uri };
                extensions.Add(added);
                return added;
            }

            foreach (var remote in CopyHeaderExtensions(RemoteTrack))
            {
                Get(remote.Uri).RemoteId = remote.Id;
            }

            var midExtension = _sendMidExtension;

            // CreateSendHeader writes the local track's extensions with IDs 1 to 14 that have a value, apart from a
            // MID of its own while the negotiated one is sent; the transport-wide sequence number goes out with
            // TransportWideCCSendId's ID whatever the track's own is.
            foreach (var local in CopyHeaderExtensions(LocalTrack))
            {
                var snapshot = Get(local.Uri);
                snapshot.LocalTrackId = local.Id;

                if (local.Id >= 1 && local.Id <= 14 && !(local is SdesMidExtension && midExtension != null) && !(local is TransportWideCCExtension))
                {
                    snapshot.SendId = local.Id;
                    snapshot.IsSentNow = true;
                }
            }

            if (midExtension != null)
            {
                var snapshot = Get(SdesMidExtension.RTP_HEADER_EXTENSION_URI);
                snapshot.SendId = midExtension.Id;
                snapshot.IsSentNow = !(_isMidAcknowledged && _midAcknowledgedSsrc == LocalTrack?.Ssrc);
            }

            int transportWideCCId = TransportWideCCSendId;
            if (transportWideCCId != 0)
            {
                var snapshot = Get(TransportWideCCExtension.RTP_HEADER_EXTENSION_URI);
                snapshot.SendId = transportWideCCId;
                snapshot.IsSentNow = true;
            }

            extensions.Sort((a, b) =>
            {
                int byId = (a.RemoteId ?? a.SendId ?? a.LocalTrackId ?? int.MaxValue).CompareTo(b.RemoteId ?? b.SendId ?? b.LocalTrackId ?? int.MaxValue);
                return byId != 0 ? byId : string.CompareOrdinal(a.Uri, b.Uri);
            });

            return extensions;
        }

        /// <summary>
        /// A track's header extensions, copied without enumerating the dictionary, which a description being set
        /// on another thread could change.
        /// </summary>
        private static RTPHeaderExtension[] CopyHeaderExtensions(MediaStreamTrack track)
        {
            var headerExtensions = track?.HeaderExtensions;
            if (headerExtensions == null || headerExtensions.Count == 0)
            {
                return Array.Empty<RTPHeaderExtension>();
            }

            var copy = new RTPHeaderExtension[headerExtensions.Count];
            headerExtensions.Values.CopyTo(copy, 0);
            return copy;
        }

#pragma warning restore SIPSORCERY002
    }
}
