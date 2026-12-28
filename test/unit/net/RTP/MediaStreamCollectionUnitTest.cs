//-----------------------------------------------------------------------------
// Filename: MediaStreamCollectionUnitTest.cs
//
// Description: Tests for MediaStreamCollection, and for an RTPSession taking
// the streams a subclass makes itself into it.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class MediaStreamCollectionUnitTest
    {
        private static readonly RtpSessionConfig _config = new RtpSessionConfig();

        private static MediaStreamTrack Pcmu() => new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
            new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });

        private static MediaStreamTrack Vp8() => new MediaStreamTrack(SDPMediaTypesEnum.video, false,
            new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000) });

        [Fact]
        public void TheStreamsAreInTheOrderAddedAndByKind()
        {
            var text = new TextStream(_config, 0);
            var video = new VideoStream(_config, 0);
            var audio0 = new AudioStream(_config, 0);
            var video1 = new VideoStream(_config, 1);
            var audio1 = new AudioStream(_config, 1);
            var streams = new MediaStreamCollection();

            foreach (var stream in new MediaStream[] { text, video, audio0, video1, audio1 })
            {
                streams.Add(stream);
            }

            Assert.Equal(new MediaStream[] { text, video, audio0, video1, audio1 }, streams.All);
            Assert.Equal(new MediaStream[] { audio0, audio1, video, video1, text }, streams.ByKind);
            Assert.Equal(new MediaStream[] { audio0, audio1 }, streams.OfKind(SDPMediaTypesEnum.audio));
            Assert.Equal(new MediaStream[] { video, video1 }, streams.OfKind(SDPMediaTypesEnum.video));
            Assert.Equal(new MediaStream[] { text }, streams.OfKind(SDPMediaTypesEnum.text));
            Assert.Empty(streams.OfKind(SDPMediaTypesEnum.application));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, streams.All.Select(x => x.MediaInsertionOrder));
        }

        /// <summary>
        /// The public list has every kind, and one an application holds isn't changed by adding a stream or
        /// by the application.
        /// </summary>
        [Fact]
        public void ASessionsMediaStreamsAreInTheOrderAdded()
        {
            using (var session = new RTPSession(false, false, false))
            {
                Assert.Empty(session.MediaStreams);

                session.addTrack(Vp8());
                session.addTrack(Pcmu());
                var before = session.MediaStreams;
                session.addTrack(Vp8());

                Assert.Equal(new MediaStream[] { session.VideoStreamList[0], session.AudioStreamList[0] }, before);
                Assert.Equal(new MediaStream[] { session.VideoStreamList[0], session.AudioStreamList[0], session.VideoStreamList[1] },
                    session.MediaStreams);
                Assert.Same(session.MediaStreams, session.MediaStreams);
                Assert.False(before is MediaStream[]);
                Assert.True(((ICollection<MediaStream>)before).IsReadOnly);
            }
        }

        [Fact]
        public void AddingAStreamAgainLeavesItWhereItIs()
        {
            var video = new VideoStream(_config, 0);
            var audio = new AudioStream(_config, 0);
            var streams = new MediaStreamCollection();
            streams.Add(video);
            streams.Add(audio);

            streams.Add(video);

            Assert.Equal(new MediaStream[] { video, audio }, streams.All);
            Assert.Equal(1, video.MediaInsertionOrder);
        }

        [Fact]
        public void AnAddDoesNotChangeWhatAReaderHas()
        {
            var audio = new AudioStream(_config, 0);
            var streams = new MediaStreamCollection();
            streams.Add(audio);
            var all = streams.All;
            var byKind = streams.ByKind;

            streams.Add(new VideoStream(_config, 0));

            Assert.Equal(new MediaStream[] { audio }, all);
            Assert.Equal(new MediaStream[] { audio }, byKind);
            Assert.Equal(2, streams.All.Length);
        }

        [Fact]
        public async Task StreamsCanBeReadWhileOthersAreAdded()
        {
            const int perThread = 200;
            var streams = new MediaStreamCollection();
            int adding = 1;

            var reader = Task.Run(() =>
            {
                while (Volatile.Read(ref adding) == 1)
                {
                    foreach (var stream in streams.ByKind)
                    {
                        Assert.NotNull(stream);
                    }
                }
            });

            try
            {
                await Task.WhenAll(
                    Task.Run(() => { for (int i = 0; i < perThread; i++) { streams.Add(new AudioStream(_config, i)); } }),
                    Task.Run(() => { for (int i = 0; i < perThread; i++) { streams.Add(new VideoStream(_config, i)); } }));
            }
            finally
            {
                Volatile.Write(ref adding, 0);
            }
            await reader;

            Assert.Equal(Enumerable.Range(1, 2 * perThread), streams.All.Select(x => x.MediaInsertionOrder));
            Assert.Equal(Enumerable.Range(0, perThread), streams.OfKind(SDPMediaTypesEnum.audio).Select(x => x.Index));
            Assert.Equal(Enumerable.Range(0, perThread), streams.OfKind(SDPMediaTypesEnum.video).Select(x => x.Index));
        }

        private sealed class OwnAudioStream : AudioStream
        {
            public OwnAudioStream(RtpSessionConfig config, int index) : base(config, index) { }
        }

        /// <summary>Makes its audio streams itself, in whichever of the methods it's told to.</summary>
        private sealed class OwnStreamsSession : RTPSession
        {
            private readonly bool _inGetNext;

            public OwnStreamsSession(bool inGetNext) : base(false, false, false)
            {
                _inGetNext = inGetNext;
            }

            private AudioStream Make()
            {
                var stream = new OwnAudioStream(rtpSessionConfig, AudioStreamList.Count);
                AudioStreamList.Add(stream);
                return stream;
            }

            protected override AudioStream GetOrCreateAudioStream(int index) =>
                _inGetNext ? base.GetOrCreateAudioStream(index) : index < AudioStreamList.Count ? AudioStreamList[index] : Make();

            protected override AudioStream GetNextAudioStreamByLocalTrack() =>
                _inGetNext ? Make() : base.GetNextAudioStreamByLocalTrack();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ASubclassesOwnStreamsAreInTheOffer(bool inGetNext)
        {
            using (var session = new OwnStreamsSession(inGetNext))
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());
                session.addTrack(Pcmu());

                Assert.All(session.AudioStreamList, x => Assert.IsType<OwnAudioStream>(x));
                Assert.Equal(2, session.AudioStreamList.Count);
                Assert.Equal(new[] { SDPMediaTypesEnum.video, SDPMediaTypesEnum.audio, SDPMediaTypesEnum.audio },
                    session.CreateOffer(null).Media.Select(x => x.Media));
            }
        }
    }
}
