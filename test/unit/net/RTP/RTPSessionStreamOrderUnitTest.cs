//-----------------------------------------------------------------------------
// Filename: RTPSessionStreamOrderUnitTest.cs
//
// Description: Tests for the order an RTPSession goes through its media streams
// in: audio, then video, then text, whichever was added first. The sessions here
// add video before audio, so going through them in the order added would give
// another result (docs/media-stream-list-refactor.md, section 2.2). Also that a
// stream a remote offer makes gets the session's AcceptRtpFromAny.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionStreamOrderUnitTest
    {
        private const string HEADER = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n";
        private const string PCMU_LINE = "m=audio 20000 RTP/AVP 0\na=rtpmap:0 PCMU/8000\n";
        private const string VP8_LINE = "m=video 20002 RTP/AVP 96\na=rtpmap:96 VP8/90000\n";

        /// <summary>A payload type no stream has.</summary>
        private const int UNKNOWN_PAYLOAD_TYPE = 77;
        private const uint SSRC = 1234;

        /// <summary>A plain RTP session that packets can be given to as if its socket received them.</summary>
        private sealed class TestSession : RTPSession
        {
            public readonly List<(SDPMediaTypesEnum Kind, int Index)> Received = new List<(SDPMediaTypesEnum Kind, int Index)>();

            public TestSession(bool isMediaMultiplexed = false) : base(isMediaMultiplexed, false, false)
            {
                OnRtpPacketReceivedByIndex += (index, _, kind, _) => Received.Add((kind, index));
            }

            public void Receive(int localPort, IPEndPoint from, int payloadType)
            {
                var packet = new RTPPacket(80);
                packet.Header.PayloadType = payloadType;
                packet.Header.SequenceNumber = 1;
                packet.Header.SyncSource = SSRC;
                OnReceive(localPort, from, packet.GetBytes());
            }
        }

        private static IPEndPoint RemoteEndPoint => new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20000);

        private static MediaStreamTrack Track(SDPMediaTypesEnum kind, params SDPAudioVideoMediaFormat[] formats) =>
            new MediaStreamTrack(kind, false, formats.ToList());

        private static MediaStreamTrack Pcmu() =>
            Track(SDPMediaTypesEnum.audio, new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU));

        private static MediaStreamTrack Vp8() =>
            Track(SDPMediaTypesEnum.video, new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000));

        [Fact]
        public void APayloadTypeBothKindsHaveIsTheAudioStreams()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Vp8());
                session.addTrack(Track(SDPMediaTypesEnum.audio, new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 96, "L16", 8000)));

                session.Receive(session.VideoStream.GetRTPChannel().RTPPort, RemoteEndPoint, 96);

                Assert.Equal(new[] { (SDPMediaTypesEnum.audio, 0) }, session.Received);
            }
        }

        [Fact]
        public void APortTheStreamsShareIsTheFirstAudioStreams()
        {
            using (var session = new TestSession(isMediaMultiplexed: true))
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());
                // With two streams of a kind the payload type isn't looked at, only the port.
                session.addTrack(Pcmu());

                int port = session.VideoStream.GetRTPChannel().RTPPort;
                Assert.Equal(port, session.AudioStream.GetRTPChannel().RTPPort);

                session.Receive(port, RemoteEndPoint, 0);

                Assert.Equal(new[] { (SDPMediaTypesEnum.audio, 0) }, session.Received);
            }
        }

        [Fact]
        public void TheSdpAddressIsFromTheAudioStreamsDestination()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());

                // An "any" destination, a stream the far end has inactive, is used as it is.
                session.VideoStream.SetDestination(new IPEndPoint(IPAddress.Loopback, 20002), new IPEndPoint(IPAddress.Loopback, 20003));
                session.AudioStream.SetDestination(new IPEndPoint(IPAddress.Any, 20000), new IPEndPoint(IPAddress.Any, 20001));

                Assert.Equal("0.0.0.0", session.CreateOffer(null).Connection.ConnectionAddress);
            }
        }

        [Fact]
        public void TheAudioFormatsNegotiatedEventIsFirst()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());

                var raised = new List<string>();
                session.OnVideoFormatsNegotiated += _ => raised.Add("video");
                session.OnAudioFormatsNegotiated += _ => raised.Add("audio");

                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(HEADER + VP8_LINE + PCMU_LINE)));

                Assert.Equal(new[] { "audio", "video" }, raised);
            }
        }

        [Fact]
        public void TheAudioStreamIsClosedFirst()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());

                var closed = new List<string>();
                session.VideoStream.OnIsClosedStateChanged += _ => closed.Add("video");
                session.AudioStream.OnIsClosedStateChanged += _ => closed.Add("audio");

                session.Close(null);

                Assert.Equal(new[] { "audio", "video" }, closed);
            }
        }

        /// <summary>The m-lines of an offer are in the order the streams were added, whatever their kind.</summary>
        [Fact]
        public void AnOffersLinesAreInTheOrderAdded()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Pcmu());
                session.addTrack(Vp8());
                session.addTrack(Pcmu());

                Assert.Equal(new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.audio },
                    session.CreateOffer(null).Media.Select(x => x.Media));
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AStreamARemoteOfferMakesGetsAcceptRtpFromAny(bool acceptRtpFromAny)
        {
            using (var session = new TestSession { AcceptRtpFromAny = acceptRtpFromAny })
            {
                session.addTrack(Pcmu());

                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(HEADER + PCMU_LINE + VP8_LINE)));

                Assert.Equal(acceptRtpFromAny, session.VideoStream.AcceptRtpFromAny);
            }
        }

        /// <summary>
        /// Video from an address the SDP didn't give is taken, and sent back to, on a stream the remote offer
        /// made and a track was then added to.
        /// </summary>
        [Fact]
        public void ATrackAddedToAnOfferedStreamAcceptsRtpFromAny()
        {
            using (var session = new TestSession { AcceptRtpFromAny = true })
            {
                session.addTrack(Pcmu());
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(HEADER + PCMU_LINE + VP8_LINE)));
                session.addTrack(Vp8());
                Assert.Single(session.VideoStreamList);

                var from = new IPEndPoint(IPAddress.Parse("198.51.100.20"), 30000);
                session.Receive(session.VideoStream.GetRTPChannel().RTPPort, from, 96);

                Assert.Equal(SSRC, session.VideoStream.RemoteTrack.Ssrc);
                Assert.Equal(from, session.VideoStream.DestinationEndPoint);
            }
        }

        /// <summary>An application can set a stream's own; an offer leaves it alone on a stream there already.</summary>
        [Fact]
        public void AnOfferKeepsAStreamsOwnAcceptRtpFromAny()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Pcmu());
                session.AudioStream.AcceptRtpFromAny = true;

                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(HEADER + PCMU_LINE)));

                Assert.True(session.AudioStream.AcceptRtpFromAny);
            }
        }

        private static MediaStreamTrack T140() =>
            Track(SDPMediaTypesEnum.text, new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000));

        [Fact]
        public void SettingAcceptRtpFromAnySetsEveryStreams()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());
                session.addTrack(Pcmu());
                session.addTrack(T140());

                session.AcceptRtpFromAny = true;

                Assert.All(session.AudioStreamList, x => Assert.True(x.AcceptRtpFromAny));
                Assert.True(session.VideoStream.AcceptRtpFromAny);
                Assert.True(session.TextStream.AcceptRtpFromAny);
            }
        }

        [Fact]
        public void TheTextFormatsNegotiatedEventIsLast()
        {
            using (var session = new TestSession())
            {
                session.addTrack(T140());
                session.addTrack(Pcmu());

                var raised = new List<string>();
                session.OnTextFormatsNegotiated += _ => raised.Add("text");
                session.OnAudioFormatsNegotiated += _ => raised.Add("audio");

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer,
                    SDP.ParseSDPDescription(HEADER + "m=text 20004 RTP/AVP 98\na=rtpmap:98 t140/1000\n" + PCMU_LINE)));

                Assert.Equal(new[] { "audio", "text" }, raised);
            }
        }

        /// <summary>A stream with nowhere to send yet is passed over for the SDP's address.</summary>
        [Fact]
        public void TheSdpAddressIsFromTheFirstStreamWithADestination()
        {
            using (var session = new TestSession())
            {
                session.addTrack(Pcmu());
                session.addTrack(Vp8());
                session.VideoStream.SetDestination(new IPEndPoint(IPAddress.Loopback, 20002), new IPEndPoint(IPAddress.Loopback, 20003));

                Assert.Equal("127.0.0.1", session.CreateOffer(null).Connection.ConnectionAddress);
            }
        }

        /// <summary>
        /// Starting starts every stream there is of a kind that hasn't been started, but none added to a kind that
        /// has, nor an inactive one.
        /// </summary>
        [Fact]
        public async Task StartStartsEachKindOnce()
        {
            using (var session = new TestSession())
            {
                bool IsStarted(MediaStream stream) => stream.RtcpSession != null && stream.RtcpSession.StartedAt != System.DateTime.MinValue;

                session.addTrack(Pcmu());
                session.addTrack(Pcmu());
                session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.text, false, T140().Capabilities, MediaStreamStatusEnum.Inactive));

                await session.Start();

                Assert.All(session.AudioStreamList, x => Assert.True(IsStarted(x)));
                Assert.False(IsStarted(session.TextStream));
                Assert.Equal((true, false, false), (session.IsAudioStarted, session.IsVideoStarted, session.IsTextStarted));

                session.addTrack(Pcmu());
                session.addTrack(Vp8());
                await session.Start();

                Assert.False(IsStarted(session.AudioStreamList[2]));
                Assert.True(IsStarted(session.VideoStream));
                Assert.Equal((true, true, false), (session.IsAudioStarted, session.IsVideoStarted, session.IsTextStarted));
            }
        }

        /// <summary>
        /// Packets go on being received while the application adds tracks on another thread. The packets have no
        /// known SSRC, so every stream is looked at for each.
        /// </summary>
        [Fact]
        public async Task PacketsCanBeReceivedWhileTracksAreAdded()
        {
            using (var session = new TestSession(isMediaMultiplexed: true))
            {
                session.addTrack(Vp8());
                session.addTrack(Pcmu());
                int port = session.AudioStream.GetRTPChannel().RTPPort;
                int received = 0;

                // Inactive tracks need no transport, so they're quick to add.
                var adding = Task.Run(() =>
                {
                    for (int i = 0; i < 300; i++)
                    {
                        session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, Pcmu().Capabilities, MediaStreamStatusEnum.Inactive));
                        session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, Vp8().Capabilities, MediaStreamStatusEnum.Inactive));
                    }
                });

                do
                {
                    session.Receive(port, RemoteEndPoint, 0);
                    received++;
                } while (!adding.IsCompleted);
                await adding;

                Assert.Equal(received, session.Received.Count);
                Assert.All(session.Received, x => Assert.Equal((SDPMediaTypesEnum.audio, 0), x));
            }
        }
    }
}
