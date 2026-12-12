//-----------------------------------------------------------------------------
// Filename: IceTests.cs
//
// Description: ICE between a browser and SIPSorcery's RTCPeerConnection:
// candidates in the descriptions or trickled, ICE restarts, and relaying
// through a TURN server.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using SIPSorcery.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// The browsers keep their default ICE behaviour throughout, host candidates hidden behind mDNS
    /// names included, so SIPSorcery has to resolve them or find the browser by its checks
    /// (peer reflexive candidates), as it does in the field.
    /// </summary>
    public class IceTests : BrowserTestBase
    {
        private const string TURN_USER = "browser-test";
        private const string TURN_PASSWORD = "browser-test-password";

        public IceTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        /// <summary>
        /// Signalling without trickle: each side's description carries every candidate it gathered and
        /// nothing is sent after it.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task CandidatesInDescriptionsOnly(Side offerer)
        {
            var (sip, signalling) = Connect();
            signalling.Trickle = false;
            Browser.AddAudio();
            sip.AddAudio();

            RTCSessionDescriptionInit offer, answer;
            if (offerer == Side.Browser)
            {
                offer = Browser.SetLocalAndGather(Browser.CreateOffer());
                sip.SetRemote(offer);
                answer = sip.CreateAnswer(waitForGathering: true);
                await sip.SetLocalAsync(answer);
                Browser.SetRemote(answer);
            }
            else
            {
                offer = sip.CreateOffer(waitForGathering: true);
                await sip.SetLocalAsync(offer);
                Browser.SetRemote(offer);
                answer = Browser.SetLocalAndGather(Browser.CreateAnswer());
                sip.SetRemote(answer);
            }
            signalling.LogDescription(offerer, offer);
            signalling.LogDescription(Signalling.Other(offerer), answer);

            Assert.Contains("a=candidate:", offer.sdp);
            Assert.Contains("a=candidate:", answer.sdp);

            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>
        /// Every candidate trickled, SIPSorcery's descriptions having none, and end-of-candidates both
        /// ways (RFC 8838).
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task CandidatesTrickledOnly(Side offerer)
        {
            var (sip, signalling) = Connect();
            signalling.SipTrickleOnly = true;
            Browser.AddAudio();
            sip.AddAudio();

            var exchange = await signalling.NegotiateAsync(offerer);
            var sipDescription = offerer == Side.Sipsorcery ? exchange.Offer : exchange.Answer;
            Assert.DoesNotContain("a=candidate:", sipDescription.sdp);

            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>
        /// An ICE restart (RFC 8445 section 9) from either side on a connected call: the offer and the
        /// answer both have new credentials (RFC 8839 section 4.4.1.1.1, RFC 9429 section 5.3.1), the
        /// call stays up and media carries on.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser, Side.Browser)]
        [InlineData(Side.Browser, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Browser)]
        public async Task IceRestart(Side initial, Side restarter)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            sip.AddAudio();
            var first = await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "audio");

            string? browserUfrag = Ufrag(first, Side.Browser);
            string? sipUfrag = Ufrag(first, Side.Sipsorcery);

            if (restarter == Side.Browser)
            {
                Browser.RestartIce();
            }
            else
            {
                sip.Pc.restartIce();
            }

            var restart = await signalling.NegotiateAsync(restarter);

            Assert.NotEqual(browserUfrag, Ufrag(restart, Side.Browser));
            Assert.NotEqual(sipUfrag, Ufrag(restart, Side.Sipsorcery));

            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "audio");
        }

        private static string? Ufrag(Exchange exchange, Side side) =>
            (exchange.Offerer == side ? exchange.OfferView : exchange.AnswerView).Sections[0].IceUfrag;

        /// <summary>
        /// Media relayed through SIPSorcery's own TURN server (RFC 8656): the browser, SIPSorcery or both
        /// limited to relay candidates (iceTransportPolicy "relay"), the browser over UDP or TCP.
        /// </summary>
        // TurnServer is marked for evaluation only (SIPSORCERY001); that's what a test can use it for.
#pragma warning disable SIPSORCERY001
        [Theory]
        [InlineData(true, false, "udp")]
        [InlineData(true, false, "tcp")]
        [InlineData(false, true, "udp")]
        [InlineData(true, true, "udp")]
        public async Task RelayOnly(bool browserRelay, bool sipRelay, string browserTransport)
        {
            var address = LocalAddress();
            int port = FreePort(address);
            using var turn = new TurnServer(new TurnServerConfig
            {
                ListenAddress = address,
                Port = port,
                Username = TURN_USER,
                Password = TURN_PASSWORD,
                EnableTcp = true,
                EnableUdp = true
            });
            turn.Start();

            var sipConfiguration = new RTCConfiguration
            {
                iceServers = new List<RTCIceServer>
                {
                    new RTCIceServer { urls = $"turn:{address}:{port}", username = TURN_USER, credential = TURN_PASSWORD }
                },
                iceTransportPolicy = sipRelay ? RTCIceTransportPolicy.relay : RTCIceTransportPolicy.all
            };
            var browserConfiguration = new
            {
                iceServers = new[]
                {
                    new { urls = $"turn:{address}:{port}?transport={browserTransport}", username = TURN_USER, credential = TURN_PASSWORD }
                },
                iceTransportPolicy = browserRelay ? "relay" : "all"
            };

            var (sip, signalling) = Connect(sipConfiguration, browserConfiguration);
            Browser.AddAudio();
            sip.AddAudio();
            await signalling.NegotiateAsync(Side.Browser);
            await signalling.WaitConnectedAsync(30000);
            await ExpectMediaAsync(sip, "audio");

            if (browserRelay)
            {
                var pair = Browser.SelectedPair();
                Assert.NotNull(pair);
                Assert.Equal("relay", pair!.Local.CandidateType);
                if (pair.Local.RelayProtocol != null)
                {
                    Assert.Equal(browserTransport, pair.Local.RelayProtocol);
                }
            }
            if (sipRelay)
            {
                var nominated = sip.Pc.GetRtpChannel().NominatedEntry;
                Assert.NotNull(nominated);
                Assert.Equal(RTCIceCandidateType.relay, nominated!.LocalCandidate.type);
            }
        }
#pragma warning restore SIPSORCERY001

        /// <summary>
        /// An IPv4 address of this machine that browsers will use for ICE: not loopback, which Firefox
        /// leaves out, and on an interface that's up, preferring one with a gateway.
        /// </summary>
        private static IPAddress LocalAddress()
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => (Interface: n, Properties: n.GetIPProperties()))
                .SelectMany(n => n.Properties.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                    .Select(a => (a.Address, HasGateway: n.Properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))))
                .OrderByDescending(a => a.HasGateway)
                .ToList();
            Assert.True(candidates.Count > 0, "This machine has no IPv4 address but loopback for a TURN server to listen on.");
            return candidates[0].Address;
        }

        /// <summary>
        /// A port free for both UDP and TCP. Random rather than the system's next ephemeral port:
        /// Windows hands those out in order, so every attempt can fall in the same block of ports
        /// reserved for TCP (netsh int ipv4 show excludedportrange protocol=tcp).
        /// </summary>
        private static int FreePort(IPAddress address)
        {
            SocketException? last = null;
            for (int attempt = 0; attempt < 100; attempt++)
            {
                int port = System.Random.Shared.Next(49152, 65536);
                try
                {
                    using var udp = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                    udp.Bind(new IPEndPoint(address, port));
                    using var tcp = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    tcp.Bind(new IPEndPoint(address, port));
                    return port;
                }
                catch (SocketException excp)
                {
                    // Taken or reserved for one of them: try another.
                    last = excp;
                }
            }
            throw new System.InvalidOperationException($"No port free for both TCP and UDP: {last?.Message}");
        }
    }
}
