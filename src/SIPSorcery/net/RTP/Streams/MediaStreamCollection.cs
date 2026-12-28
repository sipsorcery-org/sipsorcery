//-----------------------------------------------------------------------------
// Filename: MediaStreamCollection.cs
//
// Description: The media streams of an RTPSession, of every kind, in one list
// (the design is in docs/media-stream-list-refactor.md).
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
    /// The media streams of an <see cref="RTPSession"/>. Streams are only ever added: an m-line is never
    /// removed from a session (RFC 3264 section 8).
    /// </summary>
    /// <remarks>
    /// Any thread can read the streams while another adds one, without a lock: adding a stream replaces the
    /// arrays and never changes one that has been handed out. Callers mustn't change them either.
    /// </remarks>
    internal sealed class MediaStreamCollection
    {
        /// <summary>The arrays as they were after one add, so a reader gets ones that go together.</summary>
        private sealed class Snapshot
        {
            public readonly MediaStream[] All;
            public readonly IReadOnlyList<MediaStream> ReadOnly;
            public readonly MediaStream[] ByKind;
            public readonly MediaStream[] Audio;
            public readonly MediaStream[] Video;
            public readonly MediaStream[] Text;

            public Snapshot(MediaStream[] all)
            {
                All = all;
                ReadOnly = Array.AsReadOnly(all);
                Audio = all.Where(x => x.MediaType == SDPMediaTypesEnum.audio).ToArray();
                Video = all.Where(x => x.MediaType == SDPMediaTypesEnum.video).ToArray();
                Text = all.Where(x => x.MediaType == SDPMediaTypesEnum.text).ToArray();
                ByKind = Audio.Concat(Video).Concat(Text).ToArray();
            }
        }

        private readonly object _addLock = new object();
        private volatile Snapshot _streams = new Snapshot(Array.Empty<MediaStream>());

        /// <summary>
        /// The streams in the order they were added, which is the order an offer has their m-lines in unless
        /// a remote description has placed them.
        /// </summary>
        public MediaStream[] All => _streams.All;

        /// <summary>
        /// <see cref="All"/>, as a list an application can't change.
        /// </summary>
        public IReadOnlyList<MediaStream> ReadOnly => _streams.ReadOnly;

        /// <summary>
        /// The audio streams, then the video, then the text, each kind in the order added. A search for the
        /// first stream that matches something goes through them in this order, so a stream's place in it
        /// doesn't depend on which kind was added first.
        /// </summary>
        public MediaStream[] ByKind => _streams.ByKind;

        /// <summary>
        /// The streams of one kind in the order added, so each is at its <see cref="MediaStream.Index"/>.
        /// </summary>
        public MediaStream[] OfKind(SDPMediaTypesEnum kind)
        {
            var streams = _streams;

            switch (kind)
            {
                case SDPMediaTypesEnum.audio:
                    return streams.Audio;
                case SDPMediaTypesEnum.video:
                    return streams.Video;
                case SDPMediaTypesEnum.text:
                    return streams.Text;
                default:
                    return Array.Empty<MediaStream>();
            }
        }

        /// <summary>
        /// Whether there are two or more streams of any one kind. A received packet's payload type can't tell
        /// those apart.
        /// </summary>
        public bool HasSeveralOfAKind
        {
            get
            {
                var streams = _streams;
                return streams.Audio.Length > 1 || streams.Video.Length > 1 || streams.Text.Length > 1;
            }
        }

        // The searches are made for every packet received, so they're without LINQ and the closure it needs.

        /// <summary>The first stream whose remote or local track has the SSRC, or null.</summary>
        public MediaStream FindBySsrc(uint ssrc)
        {
            foreach (var stream in ByKind)
            {
                if (stream.RemoteTrack?.IsSsrcMatch(ssrc) == true || stream.LocalTrack?.IsSsrcMatch(ssrc) == true)
                {
                    return stream;
                }
            }

            return null;
        }

        /// <summary>The first stream whose remote or local track has a format with the payload type, or null.</summary>
        public MediaStream FindByPayloadType(int payloadType)
        {
            foreach (var stream in ByKind)
            {
                if (stream.RemoteTrack?.IsPayloadIDMatch(payloadType) == true || stream.LocalTrack?.IsPayloadIDMatch(payloadType) == true)
                {
                    return stream;
                }
            }

            return null;
        }

        /// <summary>The first stream that receives RTP on the local port, or null.</summary>
        public MediaStream FindByRtpPort(int port)
        {
            foreach (var stream in ByKind)
            {
                if (stream.GetRTPChannel()?.RTPPort == port)
                {
                    return stream;
                }
            }

            return null;
        }

        /// <summary>
        /// Adds an audio, video or text stream after the others and sets its
        /// <see cref="MediaStream.MediaInsertionOrder"/>. Does nothing if it's there already.
        /// </summary>
        public void Add(MediaStream stream)
        {
            lock (_addLock)
            {
                var all = _streams.All;

                if (Array.IndexOf(all, stream) >= 0)
                {
                    return;
                }

                stream.MediaInsertionOrder = all.Length + 1;
                _streams = new Snapshot(all.Append(stream).ToArray());
            }
        }
    }
}
