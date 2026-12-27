//-----------------------------------------------------------------------------
// Filename: RTPSessionTrackUnitTest.cs
//
// Description: Tests for which of an RTPSession's media streams addTrack puts a
// track on, and for removeTrack: the same for audio, video and text.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionTrackUnitTest
    {
        /// <summary>A session that can have a primary stream and SRTP keys, as a peer connection does.</summary>
        private sealed class TestSession : RTPSession
        {
            public TestSession() : base(true, true, true) { }

            public void SetPrimary(bool isVideo) => addSingleTrack(isVideo);

            public void Connect(IPEndPoint remote)
            {
                SetGlobalDestination(remote, remote);
                SetGlobalSecurityContext(PassThrough, PassThrough, PassThrough, PassThrough);
            }

            private static int PassThrough(byte[] payload, int length, out int outLength)
            {
                outLength = length;
                return 0;
            }
        }

        private static MediaStreamTrack Track(SDPMediaTypesEnum kind, bool isRemote = false)
        {
            var format = kind == SDPMediaTypesEnum.audio ? new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) :
                kind == SDPMediaTypesEnum.video ? new SDPAudioVideoMediaFormat(kind, 96, "VP8", 90000) :
                new SDPAudioVideoMediaFormat(kind, 98, "t140", 1000);

            return new MediaStreamTrack(kind, isRemote, new List<SDPAudioVideoMediaFormat> { format });
        }

        private static MediaStream[] Streams(RTPSession session, SDPMediaTypesEnum kind) =>
            kind == SDPMediaTypesEnum.audio ? session.AudioStreamList.ToArray<MediaStream>() :
            kind == SDPMediaTypesEnum.video ? session.VideoStreamList.ToArray<MediaStream>() :
            session.TextStreamList.ToArray<MediaStream>();

        [Theory]
        [InlineData(SDPMediaTypesEnum.audio, false)]
        [InlineData(SDPMediaTypesEnum.video, false)]
        [InlineData(SDPMediaTypesEnum.text, false)]
        [InlineData(SDPMediaTypesEnum.audio, true)]
        [InlineData(SDPMediaTypesEnum.video, true)]
        [InlineData(SDPMediaTypesEnum.text, true)]
        public void ATrackGoesOnTheFirstStreamOfItsKindWithout(SDPMediaTypesEnum kind, bool isRemote)
        {
            using (var session = new RTPSession(false, false, false))
            {
                MediaStreamTrack On(MediaStream stream) => isRemote ? stream.RemoteTrack : stream.LocalTrack;
                var first = Track(kind, isRemote);
                var second = Track(kind, isRemote);
                var third = Track(kind, isRemote);

                session.addTrack(first);
                session.addTrack(second);
                Assert.Equal(new[] { first, second }, Streams(session, kind).Select(On));
                Assert.Equal(new[] { 0, 1 }, Streams(session, kind).Select(x => x.Index));

                session.RequireRenegotiation = false;
                Assert.True(session.removeTrack(first));
                Assert.True(session.RequireRenegotiation);
                Assert.Equal(new[] { null, second }, Streams(session, kind).Select(On));

                session.RequireRenegotiation = false;
                Assert.False(session.removeTrack(first));
                Assert.False(session.RequireRenegotiation);

                session.addTrack(third);
                Assert.True(session.RequireRenegotiation);
                Assert.Equal(new[] { third, second }, Streams(session, kind).Select(On));
                Assert.Equal(2, session.AudioStreamList.Count + session.VideoStreamList.Count + session.TextStreamList.Count);
            }
        }

        /// <summary>A stream's local and remote tracks are each looked for on their own.</summary>
        [Theory]
        [InlineData(SDPMediaTypesEnum.audio)]
        [InlineData(SDPMediaTypesEnum.video)]
        [InlineData(SDPMediaTypesEnum.text)]
        public void ALocalAndARemoteTrackShareAStream(SDPMediaTypesEnum kind)
        {
            using (var session = new RTPSession(false, false, false))
            {
                var remote = Track(kind, true);
                var local = Track(kind);
                session.addTrack(remote);
                session.addTrack(local);

                var stream = Assert.Single(Streams(session, kind));
                Assert.Same(remote, stream.RemoteTrack);
                Assert.Same(local, stream.LocalTrack);

                Assert.True(session.removeTrack(remote));
                Assert.Same(local, stream.LocalTrack);
            }
        }

        [Fact]
        public void ATrackOfAnotherKindIsIgnored()
        {
            using (var session = new RTPSession(false, false, false))
            {
                foreach (var isRemote in new[] { true, false })
                {
                    var track = new MediaStreamTrack(SDPMediaTypesEnum.application, isRemote, new List<SDPAudioVideoMediaFormat>());
                    session.addTrack(track);
                    Assert.False(session.removeTrack(track));
                }

                Assert.Equal(0, session.AudioStreamList.Count + session.VideoStreamList.Count + session.TextStreamList.Count);
            }
        }

        /// <summary>
        /// The first stream of a kind added to a connected session shares the primary stream's transport, so it
        /// has its destination and keys: they were given to the streams there when it connected.
        /// </summary>
        [Theory]
        [InlineData(false, SDPMediaTypesEnum.video, false)]
        [InlineData(false, SDPMediaTypesEnum.text, false)]
        [InlineData(true, SDPMediaTypesEnum.audio, false)]
        [InlineData(true, SDPMediaTypesEnum.text, false)]
        [InlineData(false, SDPMediaTypesEnum.video, true)]
        [InlineData(false, SDPMediaTypesEnum.text, true)]
        [InlineData(true, SDPMediaTypesEnum.audio, true)]
        public void AStreamAddedOnceConnectedHasThePrimaryStreamsTransport(bool isVideoPrimary, SDPMediaTypesEnum kind, bool isRemote)
        {
            using (var session = new TestSession())
            {
                var remote = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20000);
                session.SetPrimary(isVideoPrimary);
                session.addTrack(Track(isVideoPrimary ? SDPMediaTypesEnum.video : SDPMediaTypesEnum.audio));
                session.Connect(remote);

                session.addTrack(Track(kind, isRemote));

                var stream = Assert.Single(Streams(session, kind));
                Assert.True(stream.IsSecurityContextReady());
                Assert.Equal(remote, stream.DestinationEndPoint);
            }
        }
    }
}
