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
            public readonly MediaStream[] ByKind;
            public readonly MediaStream[] Audio;
            public readonly MediaStream[] Video;
            public readonly MediaStream[] Text;

            public Snapshot(MediaStream[] all)
            {
                All = all;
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
