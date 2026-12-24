//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionTransportReplacementTest.cs
//
// Description: Tests of a peer connection whose remote peer replaces its ICE
// and DTLS transports, as a browser does when the first m-line of its BUNDLE
// group is stopped. The browser is two peer connections here: "old" has the
// transport it closes, and "new", with the same certificate and ICE
// credentials, the one it makes in its place.
//
// History:
// 24 Dec 2026	Claude Code - Opus 5.6	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Org.BouncyCastle.X509;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    [Trait("Category", "integration")]
    public class RTCPeerConnectionTransportReplacementTest : IDisposable
    {
        private const int CONNECT_TIMEOUT_MS = 10000;

        private readonly ILogger logger;
        private readonly RTCConfiguration _browser = new RTCConfiguration { certificates2 = new List<RTCCertificate2> { NewCertificate() } };
        private readonly RTCPeerConnection _ours;
        private readonly RTCPeerConnection _old;
        private readonly RTCPeerConnection _new;
        private readonly ConcurrentQueue<RTCPeerConnectionState> _states = new ConcurrentQueue<RTCPeerConnectionState>();

        public RTCPeerConnectionTransportReplacementTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
            _ours = NewPeer(null);
            _old = NewPeer(_browser);
            _new = NewPeer(_browser);
            _ours.onconnectionstatechange += state => _states.Enqueue(state);
        }

        public void Dispose()
        {
            _ours.close();
            _old.close();
            _new.close();
        }

        /// <summary>
        /// The remote peer closes its transport after an exchange that stopped the first m-line. We connect to the new
        /// one, in the same DTLS role, and media flows both ways again.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task FollowsTheRemotePeerToItsNewTransport(bool remoteOffersFirst)
        {
            await ConnectAsync(remoteOffersFirst);
            await StopFirstMLineAsync();
            CloseTransport(_old);

            await UntilAsync(() => _new.connectionState == RTCPeerConnectionState.connected && _ours.connectionState == RTCPeerConnectionState.connected,
                "the new transport connecting");

            Assert.Equal(new[] { RTCPeerConnectionState.connecting, RTCPeerConnectionState.connected }, _states);
            Assert.Equal(remoteOffersFirst, _ours.DtlsTransportInfo.IsClient);
            Assert.Equal(RTCSctpTransportState.Closed, _ours.sctp.state);
            await ExpectVideoAsync(_new, _ours);
            await ExpectVideoAsync(_ours, _new);
        }

        /// <summary>
        /// A close_notify goes in one datagram, and can be lost. As the DTLS server we know from the new association's
        /// ClientHello.
        /// </summary>
        [Fact]
        public async Task ANewAssociationIsFollowedWithoutACloseNotify()
        {
            await ConnectAsync(false);
            await StopFirstMLineAsync();

            await UntilAsync(() => _new.connectionState == RTCPeerConnectionState.connected && _ours.connectionState == RTCPeerConnectionState.connected,
                "the new transport connecting");

            await ExpectVideoAsync(_new, _ours);
            await ExpectVideoAsync(_ours, _new);
        }

        /// <summary>
        /// With no exchange that moved the BUNDLE group's transport, a close_notify is the remote peer closing, and we
        /// close at once.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ACloseNotifyClosesWithoutAMove(bool renegotiated)
        {
            await ConnectAsync(true);

            if (renegotiated)
            {
                await NegotiateAsync(_old, _ours);
            }

            CloseTransport(_old);

            await UntilAsync(() => _ours.connectionState == RTCPeerConnectionState.closed, "the peer connection closing", 2500);
            Assert.Equal(new[] { RTCPeerConnectionState.closed }, _states);
        }

        /// <summary>
        /// One replacement is expected for one exchange: the close_notify after it is the remote peer closing.
        /// </summary>
        [Fact]
        public async Task ACloseNotifyAfterTheReplacementCloses()
        {
            await ConnectAsync(true);
            await StopFirstMLineAsync();
            CloseTransport(_old);
            await UntilAsync(() => _new.connectionState == RTCPeerConnectionState.connected && _ours.connectionState == RTCPeerConnectionState.connected,
                "the new transport connecting");

            CloseTransport(_new);

            await UntilAsync(() => _ours.connectionState == RTCPeerConnectionState.closed, "the peer connection closing", 2500);
        }

        /// <summary>
        /// The remote peer stops the first m-line and then closes. That looks the same until no new transport connects.
        /// </summary>
        [Fact]
        public async Task ClosesIfNoNewTransportConnects()
        {
            _ours.TransportReplacementTimeoutMs = 1000;
            await ConnectAsync(true);
            await StopFirstMLineAsync(false);
            CloseTransport(_old);

            await UntilAsync(() => _ours.connectionState == RTCPeerConnectionState.closed, "the peer connection closing");
            Assert.Equal(new[] { RTCPeerConnectionState.connecting, RTCPeerConnectionState.closed }, _states);
        }

        /// <summary>
        /// The remote peer's data channels go to its new transport with a new SCTP association, the old one ended with an
        /// ABORT, as Chrome does it, or without. Ours stay open, and what's sent, or opened, in between gets there.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task DataChannelsGoToTheNewTransport(bool isAborted)
        {
            var (ours, old, @new) = await AddDataChannelsAsync();
            var received = new ConcurrentQueue<string>();
            var opened = new ConcurrentQueue<string>();
            int closed = 0;
            ours.onclose += () => Interlocked.Increment(ref closed);
            ours.onmessage += (dc, protocol, data) => received.Enqueue(Encoding.UTF8.GetString(data));
            @new.onmessage += (dc, protocol, data) => received.Enqueue(Encoding.UTF8.GetString(data));
            _new.ondatachannel += dc => opened.Enqueue(dc.label);
            await ConnectAsync(true);
            await UntilAsync(() => ours.readyState == RTCDataChannelState.open && old.readyState == RTCDataChannelState.open, "the data channel opening");

            var answer = await StopFirstMLineAsync(false);
            if (isAborted)
            {
                _old.sctp.RTCSctpAssociation.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Close called" });
            }
            CloseTransport(_old);
            await UntilAsync(() => _ours.connectionState == RTCPeerConnectionState.connecting, "the replacement being followed");
            ours.send("in between");
            var late = await _ours.createDataChannel("late");
            Assert.Equal(SetDescriptionResultEnum.OK, _new.setRemoteDescription(answer));
            await UntilAsync(() => @new.readyState == RTCDataChannelState.open, "the data channel opening on the new transport");
            @new.send("from the new");

            await UntilAsync(() => received.Contains("in between") && received.Contains("from the new"), "the messages");
            await UntilAsync(() => late.readyState == RTCDataChannelState.open && opened.Contains("late"), "the late data channel opening");
            Assert.Equal(RTCDataChannelState.open, ours.readyState);
            Assert.Equal(0, closed);
        }

        /// <summary>
        /// A data channel whose OPEN went to the transport that was on its way out is opened again on the new one.
        /// </summary>
        [Fact]
        public async Task ADataChannelNotYetAcknowledgedOpensOnTheNewTransport()
        {
            var (ours, _, _) = await AddDataChannelsAsync();
            await ConnectAsync(false);
            await UntilAsync(() => ours.readyState == RTCDataChannelState.open, "the data channel opening");

            IceChannel(_old).Close("replaced");
            var late = _ours.createDataChannel("late");
            Assert.False(late.IsCompleted);
            await StopFirstMLineAsync();

            Assert.Same(late, await Task.WhenAny(late, Task.Delay(CONNECT_TIMEOUT_MS)));
            Assert.Equal(RTCDataChannelState.open, (await late).readyState);
        }

        /// <summary>
        /// An ABORT that no replacement of the transport follows ends the data channels, late.
        /// </summary>
        [Fact]
        public async Task AnAbortWithoutAReplacementClosesTheDataChannels()
        {
            _ours.TransportReplacementTimeoutMs = 1000;
            var (ours, old, _) = await AddDataChannelsAsync();
            await ConnectAsync(true);
            await UntilAsync(() => ours.readyState == RTCDataChannelState.open && old.readyState == RTCDataChannelState.open, "the data channel opening");
            await StopFirstMLineAsync(false);

            _old.sctp.RTCSctpAssociation.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "gone" });

            await UntilAsync(() => ours.readyState == RTCDataChannelState.closed, "the data channel closing");
            Assert.Contains("gone", ours.Error);
            Assert.Equal(RTCPeerConnectionState.connected, _ours.connectionState);
        }

        /// <summary>
        /// While the remote peer's new transport is connecting nothing goes out, with the old keys or in the clear, and
        /// sending isn't an error.
        /// </summary>
        [Fact]
        public async Task NothingIsSentBetweenTheTransports()
        {
            await ConnectAsync(true);
            await StopFirstMLineAsync(false);
            CloseTransport(_old);
            await UntilAsync(() => _ours.connectionState == RTCPeerConnectionState.connecting, "the replacement being followed");

            uint sent = _ours.VideoStream.RtcpSession.PacketsSentCount;
            _ours.SendVideo(3000, new byte[100]);

            Assert.Equal(sent, _ours.VideoStream.RtcpSession.PacketsSentCount);
        }

        /// <summary>
        /// An offer that moves the BUNDLE group's transport and is rolled back moves nothing.
        /// </summary>
        [Fact]
        public async Task ARolledBackOfferIsForgotten()
        {
            await ConnectAsync(true);
            await StopFirstMLineAsync();
            CloseTransport(_old);
            await UntilAsync(() => _new.connectionState == RTCPeerConnectionState.connected && _ours.connectionState == RTCPeerConnectionState.connected,
                "the new transport connecting");

            _ours.addTrack(AudioTrack());
            var offer = _ours.createOffer();
            Assert.StartsWith("BUNDLE", SDP.ParseSDPDescription(offer.sdp).Group);
            await _ours.setLocalDescription(offer);
            await _ours.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback });
            CloseTransport(_new);

            await UntilAsync(() => _ours.connectionState == RTCPeerConnectionState.closed, "the peer connection closing", 2500);
        }

        /// <summary>
        /// Candidates are trickled for the m-line the BUNDLE group has its transport from, which isn't always the first.
        /// </summary>
        [Fact]
        public async Task CandidatesOfTheMLineWithTheTransportAreTaken()
        {
            await ConnectAsync(true);
            Assert.False(Takes(1, 40001), "A candidate for an m-line bundled on the first one's transport isn't ours.");

            await StopFirstMLineAsync(false);

            Assert.True(Takes(1, 40002), "The transport is the second m-line's now.");
            Assert.False(Takes(2, 40003), "There's no such m-line.");

            bool Takes(ushort mLineIndex, int port)
            {
                _ours.addIceCandidate(new RTCIceCandidateInit
                {
                    candidate = $"candidate:1 1 udp 2130706431 127.0.0.1 {port} typ host",
                    sdpMid = mLineIndex.ToString(),
                    sdpMLineIndex = mLineIndex
                });
                return IceChannel(_ours)._remoteCandidates.Any(x => x.port == port);
            }
        }

        /// <summary>
        /// Gives each peer connection the same data channel, one that's negotiated, as a browser's channels are already
        /// open on its new transport.
        /// </summary>
        private async Task<(RTCDataChannel ours, RTCDataChannel old, RTCDataChannel @new)> AddDataChannelsAsync()
        {
            Task<RTCDataChannel> add(RTCPeerConnection pc) => pc.createDataChannel("dc", new RTCDataChannelInit { negotiated = true, id = 100 });
            return (await add(_ours), await add(_old), await add(_new));
        }

        /// <summary>The first exchange, of audio and video, up to media flowing.</summary>
        private async Task ConnectAsync(bool remoteOffersFirst)
        {
            await NegotiateAsync(remoteOffersFirst ? _old : _ours, remoteOffersFirst ? _ours : _old);
            await UntilAsync(() => _old.connectionState == RTCPeerConnectionState.connected && _ours.connectionState == RTCPeerConnectionState.connected,
                "the first transport connecting");
            await ExpectVideoAsync(_old, _ours);
            while (_states.TryDequeue(out _)) { }
        }

        /// <summary>
        /// The remote peer stops its first m-line and offers. Its new transport has the ICE credentials of the old one,
        /// so its offer is the old one's but for its candidates: a browser has none of the new transport's until our
        /// answer arrives.
        /// </summary>
        /// <param name="connectNew">Whether the new transport is given our answer, and so connects.</param>
        /// <returns>Our answer.</returns>
        private async Task<RTCSessionDescriptionInit> StopFirstMLineAsync(bool connectNew = true)
        {
            SetCredentials(_new, IceChannel(_old));

            // Our side is connected and nominates nothing until it knows of the new transport, so the new one is to
            // win the role conflict, if there is one, and nominate. A browser that's controlled needs no nomination
            // to send its ClientHello.
            typeof(RtpIceChannel).GetField("_iceTiebreaker", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(IceChannel(_new), -1L);
            var offer = _new.createOffer();
            await _new.setLocalDescription(offer);

            var stopped = SDP.ParseSDPDescription(offer.sdp);
            Assert.StartsWith("BUNDLE 0 1", stopped.Group);
            stopped.Group = stopped.Group.Replace("BUNDLE 0 ", "BUNDLE ");
            stopped.Media[0].Port = 0;
            stopped.Media.ForEach(x => x.IceCandidates = null);
            stopped.IceCandidates = null;

            Assert.Equal(SetDescriptionResultEnum.OK, _ours.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = stopped.ToString() }));
            var answer = _ours.createAnswer();
            await _ours.setLocalDescription(answer);
            Assert.Equal(stopped.Group, SDP.ParseSDPDescription(answer.sdp).Group);

            if (connectNew)
            {
                Assert.Equal(SetDescriptionResultEnum.OK, _new.setRemoteDescription(answer));
            }

            return answer;
        }

        private static async Task NegotiateAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
        }

        /// <summary>
        /// Closes a peer's transport as a browser does, with a DTLS close_notify and no RTCP BYE.
        /// </summary>
        private static void CloseTransport(RTCPeerConnection pc)
        {
            ((DtlsSrtpTransport)Field("_dtlsHandle").GetValue(pc)).Close();
            IceChannel(pc).Close("replaced");
        }

        private static async Task ExpectVideoAsync(RTCPeerConnection from, RTCPeerConnection to)
        {
            int received = 0;
            void onPacket(System.Net.IPEndPoint ep, SDPMediaTypesEnum kind, RTPPacket packet)
            {
                if (kind == SDPMediaTypesEnum.video)
                {
                    Interlocked.Increment(ref received);
                }
            }

            to.OnRtpPacketReceived += onPacket;
            await UntilAsync(() =>
            {
                from.SendVideo(3000, new byte[100]);
                return Volatile.Read(ref received) >= 3;
            }, "video arriving");
            to.OnRtpPacketReceived -= onPacket;
        }

        private static async Task UntilAsync(Func<bool> condition, string what, int timeoutMs = CONNECT_TIMEOUT_MS)
        {
            var waited = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(waited.ElapsedMilliseconds < timeoutMs, $"Timed out after {timeoutMs} ms waiting for {what}.");
                await Task.Delay(20);
            }
        }

        private static RTCPeerConnection NewPeer(RTCConfiguration configuration)
        {
            var pc = new RTCPeerConnection(configuration);
            pc.addTrack(AudioTrack());
            pc.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96)));
            return pc;
        }

        private static MediaStreamTrack AudioTrack() =>
            new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });

        private static RTCCertificate2 NewCertificate()
        {
            var (certificate, privateKey) = DtlsUtils.CreateSelfSignedTlsCert(new BcTlsCrypto());
            return new RTCCertificate2
            {
                Certificate = new X509Certificate(certificate.GetCertificateAt(0).GetEncoded()),
                PrivateKey = privateKey
            };
        }

        private static void SetCredentials(RTCPeerConnection pc, RtpIceChannel like)
        {
            foreach (var property in new[] { nameof(RtpIceChannel.LocalIceUser), nameof(RtpIceChannel.LocalIcePassword) }
                .Select(name => typeof(RtpIceChannel).GetProperty(name)))
            {
                property.SetValue(IceChannel(pc), property.GetValue(like));
            }
        }

        private static RtpIceChannel IceChannel(RTCPeerConnection pc) => (RtpIceChannel)Field("_rtpIceChannel").GetValue(pc);

        private static FieldInfo Field(string name) =>
            typeof(RTCPeerConnection).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
    }
}
