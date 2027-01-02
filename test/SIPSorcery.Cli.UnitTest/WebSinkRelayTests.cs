//-----------------------------------------------------------------------------
// Filename: WebSinkRelayTests.cs
//
// Description: Unit tests for the route verb's --turn and --relay-only options: how
// they are parsed, what the player page is told, and that a web sink's viewer is
// answered with the relay candidate only.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Jan 2027	Aaron Clauson	Created, Wexford, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY001 // TurnServer is marked as experimental.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.Cli.Common;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class WebSinkRelayTests
{
    private static readonly AudioFormat Opus = new(AudioCodecsEnum.OPUS, 111, 48000, 2);
    private static readonly VideoFormat Vp8 = new(VideoCodecsEnum.VP8, 96);

    [Fact]
    public void No_turn_server_leaves_the_relay_unset()
    {
        Assert.True(TryParse([], false, out var relay, out string? error));
        Assert.Null(relay);
        Assert.Null(error);
    }

    [Fact]
    public void Relay_only_needs_a_turn_server_or_cloudflare_credentials()
    {
        Assert.False(TryParse([], true, out _, out string? error));
        Assert.Contains("--turn", error);
        Assert.Contains("CLOUDFLARE_TURN_KEY_ID", error);

        Assert.False(RelaySettings.TryParse([], true, false, "key1", null, "tls", out _, out _));
    }

    [Theory]
    [InlineData("tls", "turns:turn.cloudflare.com:443")]
    [InlineData("udp", "turn:turn.cloudflare.com:3478?transport=udp")]
    public void Relay_only_without_a_turn_server_uses_cloudflare(string transport, string url)
    {
        Assert.True(RelaySettings.TryParse([], true, false, "key1", "token1", transport, out var relay, out _));
        Assert.Equal(new CloudflareTurnKey("key1", "token1", url), relay!.Cloudflare);
        Assert.True(relay.RelayOnly);

        string page = new WebSinkNode(8080, Opus, Vp8, null, false, NullLogger.Instance, relay).BuildPlayerPage();
        Assert.Contains("stun:stun.cloudflare.com:3478", page);
        Assert.DoesNotContain("key1", page);
        Assert.DoesNotContain("token1", page);
    }

    [Fact]
    public void An_unknown_cloudflare_transport_is_refused()
    {
        Assert.False(RelaySettings.TryParse([], true, false, "key1", "token1", "sctp", out _, out string? error));
        Assert.Contains("sctp", error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cloudflare_is_not_used_unless_relay_only_has_no_turn_server(bool relayOnly)
    {
        string[] turn = relayOnly ? ["turn:turn.example.com;user;pass"] : [];

        Assert.True(RelaySettings.TryParse(turn, relayOnly, false, "key1", "token1", "tls", out var relay, out _));
        Assert.Null(relay?.Cloudflare);
    }

    [Theory]
    [InlineData("turn:turn.example.com")]
    [InlineData("turn:turn.example.com;user")]
    [InlineData("stun:turn.example.com;user;secret")]
    [InlineData("turn.example.com;user;secret")]
    [InlineData("turn:;user;secret")]
    public void A_malformed_turn_server_is_refused_without_repeating_the_password(string turn)
    {
        Assert.False(TryParse([turn], false, out _, out string? error));
        Assert.Contains("Could not parse TURN server", error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public void The_password_can_contain_a_semicolon()
    {
        Assert.True(TryParse(["turn:turn.example.com;user;a;b"], true, out var relay, out _));

        var config = relay!.ToConfiguration(relay.TurnServers, 1000);
        Assert.Equal("a;b", config.iceServers.Single().credential);
        Assert.Equal(RTCIceTransportPolicy.relay, config.iceTransportPolicy);
    }

    [Theory]
    [InlineData("turn:turn.example.com", "stun:turn.example.com:3478")]
    [InlineData("turn:turn.example.com:3500", "stun:turn.example.com:3500")]
    [InlineData("turn:turn.example.com:443?transport=tcp", "stun:turn.example.com")]
    [InlineData("turns:turn.example.com:5349", "stun:turn.example.com")]
    public void The_page_gets_the_server_for_stun_but_not_the_credentials(string url, string stunUrl)
    {
        Assert.True(TryParse([$"{url};user1;secret1"], true, out var relay, out _));

        string page = new WebSinkNode(8080, Opus, Vp8, null, false, NullLogger.Instance, relay).BuildPlayerPage();

        Assert.Contains($"new RTCPeerConnection({{ iceServers: [{{ urls: \"{stunUrl}\" }}] }})", page);
        Assert.DoesNotContain("user1", page);
        Assert.DoesNotContain("secret1", page);
    }

    [Fact]
    public void Without_a_turn_server_the_page_has_no_ice_servers()
        => Assert.Contains("new RTCPeerConnection()",
            new WebSinkNode(8080, Opus, Vp8, null, false, NullLogger.Instance).BuildPlayerPage());

    [Fact]
    public async Task A_relay_only_viewer_is_answered_with_just_the_relay_candidate()
    {
        int turnPort = GetFreeUdpPort();
        using var turnServer = new TurnServer(new TurnServerConfig
        {
            ListenAddress = IPAddress.Loopback, Port = turnPort, EnableTcp = false, RelayAddress = IPAddress.Loopback
        });
        turnServer.Start();

        var response = await PostOfferAsync($"turn:127.0.0.1:{turnPort};turn-user;turn-pass");

        Assert.Equal(HttpStatusCode.Created, response.Status);
        var candidates = response.Body.Split('\n').Where(x => x.StartsWith("a=candidate")).ToList();
        Assert.NotEmpty(candidates);
        Assert.All(candidates, x => Assert.Contains(" typ relay", x));
    }

    [Fact]
    public async Task A_relay_only_viewer_is_refused_when_the_turn_server_refuses_the_credentials()
    {
        int turnPort = GetFreeUdpPort();
        using var turnServer = new TurnServer(new TurnServerConfig
        {
            ListenAddress = IPAddress.Loopback, Port = turnPort, EnableTcp = false, RelayAddress = IPAddress.Loopback
        });
        turnServer.Start();

        var response = await PostOfferAsync($"turn:127.0.0.1:{turnPort};turn-user;wrong");

        Assert.Equal(HttpStatusCode.BadGateway, response.Status);
    }

    private static bool TryParse(string[] turn, bool relayOnly, out RelaySettings? relay, out string? error)
        => RelaySettings.TryParse(turn, relayOnly, false, null, null, "tls", out relay, out error);

    private static async Task<(HttpStatusCode Status, string Body)> PostOfferAsync(string turn)
    {
        Assert.True(TryParse([turn], true, out var relay, out _));

        int webPort = GetFreeTcpPort();
        await using var sink = new WebSinkNode(webPort, Opus, Vp8, null, false, NullLogger.Instance, relay);
        await sink.StartAsync(CancellationToken.None);

        using var viewer = new RTCPeerConnection();
        viewer.addTrack(new MediaStreamTrack(new List<AudioFormat> { Opus }, MediaStreamStatusEnum.RecvOnly));
        viewer.addTrack(new MediaStreamTrack(new List<VideoFormat> { Vp8 }, MediaStreamStatusEnum.RecvOnly));
        var offer = viewer.createOffer();

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var content = new StringContent(offer.sdp, Encoding.UTF8, "application/sdp");
        using var response = await client.PostAsync($"http://localhost:{webPort}/whep", content);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static int GetFreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
