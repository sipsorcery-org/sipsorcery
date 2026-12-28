//-----------------------------------------------------------------------------
// Filename: BrowserPeer.cs
//
// Description: The browser's RTCPeerConnection, as the tests see it: calls into
// harness.html through WebDriver.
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenQA.Selenium;
using SIPSorcery.Net;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// A call into the page failed: the browser rejected it, or it threw.
    /// </summary>
    public sealed class BrowserCallException : Exception
    {
        public string Function { get; }

        public BrowserCallException(string function, string error)
            : base($"Browser {function} failed: {error}")
        {
            Function = function;
        }
    }

    public sealed record BrowserTransceiver(string? Mid, string Kind, string Direction, string? CurrentDirection);

    public sealed record BrowserState(string SignalingState, string IceConnectionState, string ConnectionState,
        string IceGatheringState, int NegotiationNeeded, string? LocalSdp, string? RemoteSdp,
        IReadOnlyList<BrowserTransceiver> Transceivers);

    public sealed record BrowserRtp(string? Mid, string Kind, long Received, long Sent);

    public sealed record BrowserCandidate(string CandidateType, string? Protocol, string? Address, int? Port, string? RelayProtocol);

    public sealed record BrowserPair(BrowserCandidate Local, BrowserCandidate Remote);

    /// <summary>
    /// The browser's bandwidth estimate for what it sends (the selected candidate pair's
    /// availableOutgoingBitrate, null where the browser doesn't give it), in bits per second, and what
    /// its video senders aim for and have sent.
    /// </summary>
    public sealed record BrowserBandwidth(double? AvailableOutgoingBitrate, double? TargetBitrate, long VideoBytesSent,
        int? FrameWidth, string? Limitation);

    /// <summary>
    /// The video the browser receives, as it decodes and shows it: the counts from its statistics, and the mean
    /// red, green and blue of the middle of each quarter of the picture shown (top left, top right, bottom left,
    /// bottom right), null until there is one.
    /// </summary>
    public sealed record BrowserVideo(long FramesDecoded, long KeyFramesDecoded, long PacketsLost, int? Width, int? Height,
        string? Decoder, int[][]? Quarters);

    /// <summary>A data channel's error event (W3C RTCErrorEvent): the message, errorDetail and sctpCauseCode.</summary>
    public sealed record BrowserChannelError(string? Message, string? Detail, int? SctpCauseCode);

    /// <summary>A data channel's settings as the browser has them (W3C RTCDataChannel attributes).</summary>
    public sealed record BrowserChannelInfo(string Label, bool Ordered, int? MaxRetransmits, int? MaxPacketLifeTime,
        string Protocol, bool Negotiated, int? Id, string ReadyState);

    /// <summary>What a counted data channel has received (times in the page's milliseconds), and the states then.</summary>
    public sealed record BrowserChannelStats(long Bytes, long Messages, double? FirstAt, double? LastAt, double? ClosedAt,
        BrowserChannelError? Error, string? ReadyState, string? ConnectionState, string? SctpState);

    /// <summary>
    /// The browser's peer connection. Every call runs a function of the page's harness and waits for
    /// its promise; a rejection comes back as a <see cref="BrowserCallException"/>. Calls are one at
    /// a time: WebDriver sessions aren't safe to use from two threads.
    /// </summary>
    public sealed class BrowserPeer
    {
        private const string CALL_SCRIPT = @"
const done = arguments[arguments.length - 1];
const name = arguments[0];
const args = JSON.parse(arguments[1]);
Promise.resolve()
  .then(() => window.h[name](...args))
  .then(
    value => done(JSON.stringify({ ok: true, value: value === undefined ? null : value })),
    e => done(JSON.stringify({ ok: false, error: (e && e.name ? e.name + ': ' : '') + (e && e.message ? e.message : String(e)) })));";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private readonly IWebDriver _driver;
        private readonly object _lock = new object();

        /// <summary>Set once a remote description has been applied, so candidates can be added.</summary>
        public bool HasRemoteDescription { get; private set; }

        public BrowserPeer(IWebDriver driver)
        {
            _driver = driver;
        }

        public JsonElement Call(string function, params object?[] args)
        {
            string resultJson;
            lock (_lock)
            {
                var result = ((IJavaScriptExecutor)_driver).ExecuteAsyncScript(CALL_SCRIPT, function, JsonSerializer.Serialize(args));
                resultJson = result as string ?? throw new BrowserCallException(function, $"the page returned {result ?? "nothing"}.");
            }

            using var doc = JsonDocument.Parse(resultJson);
            var root = doc.RootElement;
            if (!root.GetProperty("ok").GetBoolean())
            {
                throw new BrowserCallException(function, root.GetProperty("error").GetString() ?? "unknown error");
            }
            return root.GetProperty("value").Clone();
        }

        private T Call<T>(string function, params object?[] args) =>
            Call(function, args).Deserialize<T>(JsonOptions) ?? throw new BrowserCallException(function, "it returned null.");

        /// <summary>Creates the page's peer connection, with an RTCConfiguration as the browser takes it.</summary>
        public void Create(object? configuration = null) => Call("create", configuration);

        /// <summary>Adds an audio track, optionally limited to some codecs (mime types). Returns its id.</summary>
        public int AddAudio(params string[] codecs) => Call<int>("addAudio", (object?)(codecs.Length > 0 ? codecs : null));

        /// <summary>Adds a video track, optionally limited to some codecs (mime types). Returns its id.</summary>
        public int AddVideo(params string[] codecs) => Call<int>("addVideo", (object?)(codecs.Length > 0 ? codecs : null));

        /// <summary>
        /// Adds a video track of random pixels, which no encoder can compress, so the browser sends as much as its
        /// bandwidth estimate allows.
        /// </summary>
        public int AddNoiseVideo(int width, int height) => Call<int>("addVideo", null, new { width, height, noise = true });

        /// <summary>
        /// Adds a video track of coloured, labelled tiles moving across the frame: detailed and in motion like a
        /// camera's picture but compressible, so the browser picks its resolution as it would for a camera.
        /// </summary>
        public int AddMovingVideo(int width, int height, int fps) => Call<int>("addVideo", null, new { width, height, moving = true, fps });

        /// <summary>Adds a video track sent in one codec with a WebRTC-SVC scalability mode, e.g. L1T3.</summary>
        public int AddLayeredVideo(string codec, string scalabilityMode) => Call<int>("addVideo", new[] { codec }, new { scalabilityMode, fps = 30 });

        public void RemoveTrack(int trackId) => Call("removeTrack", trackId);

        public string? TrackMid(int trackId)
        {
            var value = Call("trackMid", trackId);
            return value.ValueKind == JsonValueKind.Null ? null : value.GetString();
        }

        public void SetDirection(string mid, string direction) => Call("setDirection", mid, direction);

        public void StopTransceiver(string mid) => Call("stopTransceiver", mid);

        /// <summary>Creates a data channel; the options not given keep the browser's defaults (ordered and reliable).</summary>
        public void CreateDataChannel(string label, bool? ordered = null, int? maxRetransmits = null, int? maxPacketLifeTime = null) =>
            Call("createDataChannel", label, new { ordered, maxRetransmits, maxPacketLifeTime });

        /// <summary>The channel's settings as the browser has them.</summary>
        public BrowserChannelInfo ChannelInfo(string label) => Call<BrowserChannelInfo>("channelInfo", label);

        public void Send(string label, string message) => Call("send", label, message);

        /// <summary>Sends messages 0 to <paramref name="count"/> - 1 in one go, as <see cref="SctpPacketFilter.Format"/> makes them.</summary>
        public void SendNumbered(string label, int count, int size) => Call("sendNumbered", label, count, size);

        public IReadOnlyList<string> Messages(string label) => Call<List<string>>("messages", label);

        /// <summary>Counts what arrives on the channel from now on, rather than keeping it: for bulk transfers.</summary>
        public void CountChannel(string label) => Call("countChannel", label);

        /// <summary>The counts <see cref="CountChannel"/> keeps, with the channel's and connection's states.</summary>
        public BrowserChannelStats ChannelStats(string label) => Call<BrowserChannelStats>("channelStats", label);

        public void WaitForChannel(string label, int timeoutMs = 15000) => Call("waitForChannel", label, timeoutMs);

        public RTCSessionDescriptionInit CreateOffer(bool iceRestart = false) =>
            ToInit(Call("createOffer", iceRestart ? new { iceRestart = true } : null));

        public RTCSessionDescriptionInit CreateAnswer() => ToInit(Call("createAnswer"));

        /// <summary>Sets the local description: the one given, or with none the one the browser creates.</summary>
        public RTCSessionDescriptionInit SetLocal(RTCSessionDescriptionInit? description = null) =>
            ToInit(Call("setLocal", FromInit(description)));

        /// <summary>Sets the local description and returns it once ICE gathering is complete, every candidate in it.</summary>
        public RTCSessionDescriptionInit SetLocalAndGather(RTCSessionDescriptionInit? description = null, int timeoutMs = 15000) =>
            ToInit(Call("setLocalAndGather", FromInit(description), timeoutMs));

        public void SetRemote(RTCSessionDescriptionInit description)
        {
            Call("setRemote", FromInit(description));
            HasRemoteDescription = true;
        }

        public void Rollback() => Call("rollback");

        /// <summary>Adds a remote candidate; null is end-of-candidates.</summary>
        public void AddCandidate(object? candidate) => Call("addCandidate", candidate);

        /// <summary>The local candidates gathered since the last call, as RTCIceCandidateInit JSON; null is end-of-candidates.</summary>
        public IReadOnlyList<JsonElement?> TakeCandidates()
        {
            var value = Call("takeCandidates");
            return value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? (JsonElement?)null : e.Clone()).ToList();
        }

        public void RestartIce() => Call("restartIce");

        /// <summary>
        /// Waits in the page for a peer connection property to take one of the values; fails at once on
        /// one of the failures.
        /// </summary>
        public string WaitFor(string property, string[] values, string[]? failures = null, int timeoutMs = 15000) =>
            Call("waitFor", property, values, failures ?? Array.Empty<string>(), timeoutMs).GetString() ?? string.Empty;

        public BrowserState State() => Call<BrowserState>("state");

        public IReadOnlyList<BrowserRtp> Rtp() => Call<List<BrowserRtp>>("rtp");

        public BrowserBandwidth Bandwidth() => Call<BrowserBandwidth>("bandwidth");

        public BrowserVideo ReceivedVideo() => Call<BrowserVideo>("receivedVideo");

        public BrowserPair? SelectedPair()
        {
            var value = Call("selectedPair");
            return value.ValueKind == JsonValueKind.Null ? null : value.Deserialize<BrowserPair>(JsonOptions);
        }

        public string Events() => Call("events").GetRawText();

        /// <summary>The page's media sources (audio context, tracks, video encoding), as JSON.</summary>
        public string Media() => Call("media").GetRawText();

        /// <summary>
        /// Keeps a (fake) microphone open for the page's life. Firefox gathers host candidates only
        /// on the interface of its default route unless the page is capturing, and finds that
        /// interface by routing to a public address: where it can't, it gathers none at all.
        /// </summary>
        public void HoldMicrophone() => Call("holdMicrophone");

        public void Close() => Call("close");

        private static object? FromInit(RTCSessionDescriptionInit? init) =>
            init == null ? null : new { type = init.type.ToString(), sdp = init.sdp };

        private static RTCSessionDescriptionInit ToInit(JsonElement value) => new RTCSessionDescriptionInit
        {
            type = Enum.Parse<RTCSdpType>(value.GetProperty("type").GetString()!),
            sdp = value.GetProperty("sdp").GetString()
        };
    }
}
