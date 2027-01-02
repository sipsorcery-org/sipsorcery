//-----------------------------------------------------------------------------
// Filename: Edges.cs
//
// Description: The v0.1 edges the "route" verb can attach to a stream graph, plus
// the factory that turns a --from/--to spec into a node. An edge spec is either a
// bare keyword/path (a file, "play", "null", "-") or "scheme:rest" (e.g.
// "whep:https://host/whep"). The factory is the single place schemes are mapped to
// node implementations, so adding a transport edge (whip, sip, livekit) later is a
// new case here and nothing else.
//
// v0.1 sources: testpattern (a generated H264 pattern) and whep (a
// live WebRTC ingress). v0.1 sinks: a file, an ffplay window ("play"), discard
// ("null") or the bitstream on stdout ("-"). All sink frames stay ENCODED - the
// graph repacketises, it does not transcode.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 18 Jun 2026	Aaron Clauson	Created, Wexford, Ireland.
// 23 Jun 2026	Aaron Clauson	Wired the sip: source (with an optional ffmpeg audio-scope video)
//                              and the whip: sink so a call can be bridged to a WebRTC endpoint.
// 16 Nov 2026	Aaron Clauson	Wired the sip: sink, so a stream can be sent to a SIP phone.
// 21 Nov 2026	Aaron Clauson	--video-encoder av1.net: the test pattern encoded by the managed
//                              SIPSorcery.AV1 encoder instead of ffmpeg.
// 02 Jan 2027	Aaron Clauson	Added the testcard source.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.AV1;
using SIPSorcery.Cli.Common;
using SIPSorcery.Media;
using SIPSorcery.SIP;
using SIPSorcery.VP9;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;
using Vpx.Net;

namespace SIPSorcery.Cli.Commands.Route;

/// <summary>
/// The knobs an edge needs from the verb: frame rate for generators / the scope video, auth and
/// timeout for transports, the scope options for a sip: source, and SIP credentials.
/// </summary>
public sealed record EdgeOptions(
    int Fps,
    string? Token,
    int TimeoutSeconds,
    bool Scope = false,
    string ScopeMode = "waves",
    string ScopeSize = "640x360",
    string? FfmpegPath = null,
    string? SipUsername = null,
    string? SipPassword = null,
    string AudioCodec = "opus",
    string? VideoCodec = null,
    bool OpenBrowser = false,
    string? LiveKitUrl = null,
    string? LiveKitApiKey = null,
    string? LiveKitApiSecret = null,
    string? CloudflareAppId = null,
    string BrowserSize = "640x360",
    string? VideoEncoder = null,
    RelaySettings? Relay = null);

/// <summary>Resolves the --audio-codec name to the audio format a source produces and a sink offers.</summary>
public static class RouteAudio
{
    /// <summary>The codec a route uses when --audio-codec is not given: the universal WebRTC codec.</summary>
    public const string DEFAULT_CODEC = "opus";

    public static bool TryResolveCodec(string? name, out AudioFormat format, out string? error) =>
        CodecSelection.TryResolveAudio(string.IsNullOrWhiteSpace(name) ? DEFAULT_CODEC : name,
            CodecSelection.AUDIO_OPTION, out format, out error);
}

/// <summary>
/// Resolves the --video-codec name to the single video format the graph's edges send and receive.
/// Unset (null) leaves each edge on its own default: H264 for a send-only edge, the full supported
/// list for a receive-only one. Set, it pins exactly that codec on every edge, so a run that cannot
/// negotiate it fails rather than quietly using something else.
/// </summary>
public static class RouteVideo
{
    /// <summary>The --video-encoder option name.</summary>
    public const string ENCODER_OPTION = "--video-encoder";

    /// <summary>The native SIPSorceryMedia.FFmpeg encoder, any codec: the test pattern's default.</summary>
    public const string DEFAULT_ENCODER = "ffmpeg";

    /// <summary>The managed SIPSorcery.AV1 (av1rt) encoder: AV1 only, no native dependencies.</summary>
    public const string AV1_NET_ENCODER = "av1.net";

    /// <summary>The source that generates the library's test pattern image.</summary>
    public const string TESTPATTERN_SOURCE = "testpattern";

    /// <summary>The source that draws the library's test card.</summary>
    public const string TESTCARD_SOURCE = "testcard";

    /// <summary>True if a --from spec is for the source that draws the test card.</summary>
    public static bool IsTestCard(string? from) => IsSource(from, TESTCARD_SOURCE);

    /// <summary>True if a --from spec is for a source whose video is encoded here, rather than relayed.</summary>
    public static bool IsGenerated(string? from) => IsTestCard(from) || IsSource(from, TESTPATTERN_SOURCE);

    private static bool IsSource(string? from, string scheme) =>
        string.Equals(from?.Split(':')[0].Trim(), scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The codec every edge of a one-way route uses when --video-codec was left out, or null for each
    /// edge to keep its own default. The managed AV1 encoder only produces AV1. The test card is sent
    /// in VP8, so that it needs no native encoder.
    /// </summary>
    public static string? GetDefaultCodec(string? from, string? encoder) =>
        IsAv1Net(encoder) ? "av1" : IsTestCard(from) ? "vp8" : null;

    public static bool TryResolveCodec(string? name, out VideoFormat format, out string? error) =>
        CodecSelection.TryResolveVideo(name, CodecSelection.VIDEO_OPTION, out format, out error);

    /// <summary>True for the managed AV1 encoder's name.</summary>
    public static bool IsAv1Net(string? encoder) =>
        string.Equals(encoder?.Trim(), AV1_NET_ENCODER, StringComparison.OrdinalIgnoreCase);

    // The managed AV1 encoder's own default is libwebrtc's 35 Mbps; the test pattern needs far less.
    private const int AV1_NET_BITRATE_KBPS = 2000;

    /// <summary>Creates the --video-encoder the test pattern source encodes with at <paramref name="fps"/>.</summary>
    /// <remarks>
    /// The managed AV1 encoder's own default is a key frame only on request, and the graph does not
    /// carry a viewer's PLI back to the encoder, so a viewer joining after the first frame would never
    /// get a picture. A key frame every second (as the ffmpeg encoders' GOP gives) lets one join.
    /// </remarks>
    public static IVideoEncoder CreateEncoder(string? encoder, int fps) =>
        IsAv1Net(encoder)
            ? new AV1VideoEncoder(new Av1rt.Av1EncoderOptions
            {
                FrameRate = fps,
                TargetBitrateKbps = AV1_NET_BITRATE_KBPS,
                KeyFrameInterval = Math.Max(1, fps),
            })
            : new FFmpegVideoEncoder();

    /// <summary>
    /// Creates the encoder for the test card: the library's own for the codec if there is one and no
    /// --video-encoder was given, otherwise as for the test pattern. There is a key frame every second,
    /// for the reason given for <see cref="CreateEncoder"/>.
    /// </summary>
    public static IVideoEncoder CreateTestCardEncoder(string? encoder, VideoCodecsEnum codec, int fps) =>
        !string.IsNullOrWhiteSpace(encoder) ? CreateEncoder(encoder, fps) : codec switch
        {
            VideoCodecsEnum.VP8 => new VP8Codec { KeyframeIntervalFrames = Math.Max(1, fps) },
            VideoCodecsEnum.VP9 => new VP9Codec(keyFrameInterval: Math.Max(1, fps)),
            VideoCodecsEnum.AV1 => CreateEncoder(AV1_NET_ENCODER, fps),
            _ => CreateEncoder(DEFAULT_ENCODER, fps),
        };
}

/// <summary>
/// A generated test pattern source: the zero dependency ingress for demonstrating the graph. Emits an
/// H264 video test pattern (the library's VideoTestPatternSource + ffmpeg encoder) AND a music audio
/// track (AudioExtrasSource) in the requested codec (PCMU by default, or Opus / PCMA), each encoded
/// frame fanned into the graph as a <see cref="MediaFrame"/>. The audio relays unchanged onto a whip:
/// sink (repacketise, not transcode); a video-only sink (file/play/-) ignores the audio frames. Per
/// stream the RTP timestamp is accumulated from the per frame duration so a sink gets a monotonic clock.
/// The testcard source is the same with the library's VideoTestCardSource for the picture.
/// </summary>
public sealed class TestPatternSourceNode : ISourceNode
{
    private readonly string _name;
    private readonly IVideoSource _source;
    private readonly AudioExtrasSource _audioSource;
    private readonly VideoFormat _format;
    private readonly AudioFormat _audioFormat;
    private readonly int _fps;
    private readonly ILogger _logger;
    private uint _timestamp;
    private uint _audioTimestamp;
    private long _videoFrames;

    public event Action<MediaFrame>? OnFrame;

    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // A generator never ends on its own; the run is bounded by --duration / cancellation. It fails if the
    // video can't be encoded at all.
    public Task Completion => _completion.Task;

    public long? ConnectTimeMs => null;

    public TestPatternSourceNode(int fps, AudioFormat audioFormat, VideoFormat videoFormat, IVideoEncoder encoder, ILogger logger, bool isTestCard = false)
    {
        _name = isTestCard ? RouteVideo.TESTCARD_SOURCE : RouteVideo.TESTPATTERN_SOURCE;
        _fps = fps;
        _audioFormat = audioFormat;
        _format = videoFormat;
        _logger = logger;

        if (isTestCard)
        {
            var card = new VideoTestCardSource(encoder);
            card.SetFrameRate(fps);
            card.OnVideoSourceError += HandleVideoError;
            _source = card;
        }
        else
        {
            var pattern = new VideoTestPatternSource(encoder);
            pattern.SetFrameRate(fps);
            _source = pattern;
        }

        _source.RestrictFormats(f => f.Codec == _format.Codec);
        _source.OnVideoSourceEncodedSample += HandleEncoded;

        // The AudioEncoder only offers Opus when explicitly asked, so build it to match the format.
        _audioSource = new AudioExtrasSource(new AudioEncoder(includeOpus: audioFormat.Codec == AudioCodecsEnum.OPUS),
            new AudioSourceOptions { AudioSource = AudioSourcesEnum.Music });
        _audioSource.RestrictFormats(f => f.Codec == audioFormat.Codec);
        _audioSource.OnAudioSourceEncodedSample += HandleAudioEncoded;
    }

    private void HandleEncoded(uint durationRtpUnits, byte[] sample)
    {
        Interlocked.Increment(ref _videoFrames);
        _timestamp += durationRtpUnits;
        OnFrame?.Invoke(MediaFrame.ForVideo(sample, _timestamp, _format, durationRtpUnits));
    }

    /// <summary>
    /// Ends the run if the first frame can't be encoded, as happens when the codec needs ffmpeg and it
    /// isn't installed. Otherwise the music alone would look like a route that worked.
    /// </summary>
    private void HandleVideoError(string error)
    {
        if (Interlocked.Read(ref _videoFrames) == 0)
        {
            _completion.TrySetException(new EdgeException(
                $"The {_name} source could not encode {_format.Codec}. {error} H264, H265 and {RouteVideo.ENCODER_OPTION} {RouteVideo.DEFAULT_ENCODER} need the ffmpeg libraries to be installed."));
        }
    }

    private void HandleAudioEncoded(uint durationRtpUnits, byte[] sample)
    {
        _audioTimestamp += durationRtpUnits;
        OnFrame?.Invoke(MediaFrame.ForAudio(sample, _audioTimestamp, durationRtpUnits, _audioFormat));
    }

    public async Task StartAsync(CancellationToken ct)
    {
        _source.SetVideoSourceFormat(_format);
        _audioSource.SetAudioSourceFormat(_audioFormat);
        await _source.StartVideo().ConfigureAwait(false);
        await _audioSource.StartAudio().ConfigureAwait(false);
        _logger.LogDebug("{Source} source started: {VideoCodec} @ {Fps}fps + {Codec} music.", _name, _format.Codec, _fps, _audioFormat.Codec);
    }

    public string Describe() =>
        $"{_name} {_format.Codec.ToString().ToLowerInvariant()} @ {_fps}fps + music ({_audioFormat.Codec.ToString().ToLowerInvariant()})";

    public async ValueTask DisposeAsync()
    {
        _source.OnVideoSourceEncodedSample -= HandleEncoded;
        _audioSource.OnAudioSourceEncodedSample -= HandleAudioEncoded;
        try { await _source.CloseVideo().ConfigureAwait(false); } catch { /* best effort */ }
        try { await _audioSource.CloseAudio().ConfigureAwait(false); } catch { /* best effort */ }
        (_source as IDisposable)?.Dispose();
    }
}

/// <summary>
/// An egress edge backed by the shared <see cref="VideoSink"/>: writes the still encoded bitstream to
/// a file (VP8 in IVF, H264/H265 as Annex B), an ffplay window ("play"), stdout ("-") or discards it
/// ("null"). The sink does its IO on its own worker thread, so Write never blocks the source.
/// </summary>
public sealed class VideoSinkNode : ISinkNode
{
    private readonly VideoSink _sink;
    private readonly string _spec;

    public VideoSinkNode(VideoSink sink, string spec)
    {
        _sink = sink;
        _spec = spec;
    }

    public bool IsStdout => _sink.IsStdout;

    // The underlying VideoSink starts lazily on the first frame, so there is nothing to bring up.
    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public void Write(MediaFrame frame)
    {
        // A video sink ignores any audio frames a source fans to it (e.g. a sip: source forwarding
        // audio alongside a scope video).
        if (frame.Kind != MediaKind.Video)
        {
            return;
        }

        _sink.WriteFrame(frame.Payload, frame.RtpTimestamp, frame.VideoFormat);
    }

    public SinkStats GetStats() => new(_sink.FramesWritten, _sink.BytesWritten, _sink.DroppedFrames);

    public string Describe() => _spec;

    public ValueTask DisposeAsync()
    {
        _sink.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Maps a --from/--to edge spec to a node. The single extension point for new edge schemes.</summary>
public static class EdgeFactory
{
    public static ISourceNode CreateSource(string spec, EdgeOptions options, ILogger logger)
    {
        var (scheme, rest) = Split(spec);

        switch (scheme)
        {
            case RouteVideo.TESTPATTERN_SOURCE:
                return new TestPatternSourceNode(options.Fps, ResolveAudioFormat(options), ResolveSendVideoFormat(options),
                    RouteVideo.CreateEncoder(options.VideoEncoder, options.Fps), logger);

            case RouteVideo.TESTCARD_SOURCE:
                var cardFormat = ResolveSendVideoFormat(string.IsNullOrWhiteSpace(options.VideoCodec)
                    ? options with { VideoCodec = RouteVideo.GetDefaultCodec(spec, options.VideoEncoder) }
                    : options);
                return new TestPatternSourceNode(options.Fps, ResolveAudioFormat(options), cardFormat,
                    RouteVideo.CreateTestCardEncoder(options.VideoEncoder, cardFormat.Codec, options.Fps), logger, isTestCard: true);

            case "whep":
                if (string.IsNullOrWhiteSpace(rest))
                {
                    throw new EdgeException("The whep source needs a URL, e.g. --from whep:https://host/api/whep.");
                }
                return new WhepSourceNode(rest!, ResolveReceiveVideoFormats(options), options.Token, options.TimeoutSeconds, logger);

            case "browser":
                // A browser tab as the publisher: the demand-driven mirror of whep: (that one dials
                // out, this one waits to be dialled). The spec is an optional port, as for the web
                // sink. Frames entering the graph were packetised by libwebrtc, so a sink downstream
                // is carrying genuinely external RTP that our depacketisers reassembled.
                return CreateBrowserSource(rest, options, logger);

            case "sip":
            case "sips":
                if (string.IsNullOrWhiteSpace(rest))
                {
                    throw new EdgeException("The sip source needs a destination, e.g. --from sip:music@iptel.org.");
                }
                // SipDestination handles both the "sip:"/"sips:" form and a bare user@host, so pass
                // the original spec rather than the scheme-stripped rest.
                return CreateSipSource(spec, options, logger);

            case "livekit":
                return CreateLiveKitSource(rest, options, logger);

            case "cloudflare":
                return CreateCloudflareSource(rest, options, logger);

            case "term":
            case "web":
                // Only meaningful two-way (a microphone + speaker); the one-way form of these is a sink.
                throw new EdgeException(
                    $"'{scheme}' as a --from source captures your microphone, so it needs a two-way route: add --duplex " +
                    "(it is two-way automatically when the other end is an agent). For a browser publishing a " +
                    "generated video test pattern one-way, use --from browser.");

            case "whip":
                throw new EdgeException(
                    $"'{scheme}' as a --from source is not wired into route yet (sources: testpattern, testcard, browser[:port], whep:<url>, sip:<uri>, livekit[:room], cloudflare:<sessionId>). " +
                    "Use whep:<url> to receive a WHIP/WHEP stream today.");

            default:
                // A bare user@host (no scheme) is taken as a SIP destination, so "--from music@iptel.org" works.
                if (spec.Contains('@'))
                {
                    return CreateSipSource(spec, options, logger);
                }
                throw new EdgeException($"Unknown --from edge '{spec}'. Sources: testpattern, testcard, browser[:port], whep:<url>, sip:<uri>, livekit[:room], cloudflare:<sessionId>.");
        }
    }

    /// <summary>
    /// Builds a sip: source: a SIP call whose received audio is forwarded into the graph. When the
    /// verb's --scope option is set the source is wrapped in an <see cref="AudioScopeTransform"/> so
    /// it also emits a generated audio-scope video.
    /// </summary>
    private static ISourceNode CreateSipSource(string sipSpec, EdgeOptions options, ILogger logger)
    {
        if (!SipDestination.TryParse(sipSpec, out SIPURI uri, out string? error))
        {
            throw new EdgeException(error!);
        }

        var graphFormat = ResolveAudioFormat(options);   // the codec the graph/sinks want (opus by default)

        // Offer OPUS first then a G.711 fallback when the graph is OPUS, so the call is carried in OPUS
        // end to end whenever the far end supports it and only falls back to (and transcodes) G.711 when
        // that is all there is. When the user forced a G.711 graph (--audio-codec pcmu/pcma) offer just it.
        ISourceNode source = new SipSourceNode(uri, SipAudioOffer(graphFormat), options.SipUsername, options.SipPassword, options.TimeoutSeconds, logger);

        // The scope decodes the call audio for its waveform; it sits inside the transcode so it sees the
        // negotiated codec directly (it decodes by the frame's format, so it handles G.711 or OPUS).
        if (options.Scope)
        {
            source = new AudioScopeTransform(source, options, logger);
        }

        // Bridge whatever the call negotiated up to the graph codec. The transform is a no-op pass-through
        // when the negotiated codec already matches (e.g. OPUS negotiated for an OPUS graph) and only
        // transcodes otherwise (e.g. a G.711 gateway -> OPUS), so it is always safe to wrap.
        source = new AudioTranscodeTransform(source, graphFormat, logger);

        return source;
    }

    /// <summary>
    /// Builds a sip: sink: a SIP call that the graph's media is sent down, send-only. It offers the
    /// graph's codecs so the frames relay unchanged. With an Opus graph a G.711 fallback follows, as
    /// the sip: source offers, and the sink transcodes to it if that's what the phone takes. Video is
    /// the graph's single send codec; when --video-codec pinned it, a call without it fails the run.
    /// </summary>
    private static ISinkNode CreateSipSink(string sipSpec, EdgeOptions options, ILogger logger)
    {
        if (!SipDestination.TryParse(sipSpec, out SIPURI uri, out string? error))
        {
            throw new EdgeException(error!);
        }

        return new SipSinkNode(uri, SipAudioOffer(ResolveAudioFormat(options)), ResolveSendVideoFormat(options),
            videoRequired: ResolveVideoFormat(options) != null, options.SipUsername, options.SipPassword, options.TimeoutSeconds, logger);
    }

    /// <summary>
    /// What a sip: edge offers for a graph codec: Opus first then a G.711 fallback when the graph is
    /// Opus, so the call is carried in Opus whenever the far end supports it; just the codec when the
    /// user forced a G.711 graph (--audio-codec pcmu/pcma).
    /// </summary>
    private static List<AudioFormat> SipAudioOffer(AudioFormat graphFormat) =>
        graphFormat.Codec == AudioCodecsEnum.OPUS
            ? new List<AudioFormat>
              {
                  AudioCommonlyUsedFormats.OpusWebRTC,
                  new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                  new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA)
              }
            : new List<AudioFormat> { graphFormat };

    /// <summary>
    /// Builds a livekit: sink: publish the graph's media into a LiveKit room. The room is the edge's
    /// "rest" (a random name if omitted); the URL/key/secret come from the --url/--api-key/--api-secret
    /// options, falling back to the LIVEKIT_* environment variables. LiveKit's room pipeline requires
    /// OPUS audio, so the edge requires --audio-codec opus.
    /// </summary>
    private static ISinkNode CreateLiveKitSink(string? rest, EdgeOptions options, ILogger logger)
    {
        string? url = options.LiveKitUrl ?? Environment.GetEnvironmentVariable("LIVEKIT_WEBSOCKET_URL");
        string? apiKey = options.LiveKitApiKey ?? Environment.GetEnvironmentVariable("LIVEKIT_API_KEY");
        string? apiSecret = options.LiveKitApiSecret ?? Environment.GetEnvironmentVariable("LIVEKIT_API_SECRET");

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret))
        {
            throw new EdgeException(
                "The livekit sink needs a URL, API key and API secret (--url/--api-key/--api-secret or " +
                "LIVEKIT_WEBSOCKET_URL/LIVEKIT_API_KEY/LIVEKIT_API_SECRET).");
        }

        var audioFormat = ResolveAudioFormat(options);
        if (audioFormat.Codec != AudioCodecsEnum.OPUS)
        {
            throw new EdgeException("The livekit sink requires OPUS audio; pass --audio-codec opus (LiveKit's room pipeline does not carry G.711).");
        }

        string room = string.IsNullOrWhiteSpace(rest) ? $"cli-{Guid.NewGuid().ToString("N")[..8]}" : rest!;

        return new LiveKitSinkNode(url!, apiKey!, apiSecret!, room, audioFormat, ResolveSendVideoFormat(options), options.TimeoutSeconds, logger);
    }

    /// <summary>
    /// Builds a cloudflare: sink: create a Cloudflare Realtime SFU session and publish the graph's media
    /// to it. The app ID and API token come from --app-id/--token, falling back to the CLOUDFLARE_APPID
    /// and CLOUDFLARE_API_TOKEN environment variables. Cloudflare allocates the session id (printed at
    /// start), so unlike a livekit room there is no name to pass.
    /// </summary>
    private static ISinkNode CreateCloudflareSink(EdgeOptions options, ILogger logger)
    {
        string? appId = options.CloudflareAppId ?? Environment.GetEnvironmentVariable("CLOUDFLARE_APPID");
        string? token = options.Token ?? Environment.GetEnvironmentVariable("CLOUDFLARE_API_TOKEN");

        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(token))
        {
            throw new EdgeException(
                "The cloudflare sink needs an app ID and API token (--app-id/--token or " +
                "CLOUDFLARE_APPID/CLOUDFLARE_API_TOKEN).");
        }

        return new CloudflareSinkNode(appId!, token!, ResolveAudioFormat(options), ResolveSendVideoFormat(options), options.TimeoutSeconds, logger);
    }

    /// <summary>
    /// Builds a cloudflare: source: subscribe to (pull) the tracks a CloudflareSinkNode published into an
    /// SFU session. The "rest" is the publisher's session id (printed by the sink); the pulled track names
    /// are the ones the sink publishes (cli-video / cli-audio). App ID and token resolve as for the sink.
    /// </summary>
    private static ISourceNode CreateCloudflareSource(string? rest, EdgeOptions options, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(rest))
        {
            throw new EdgeException("The cloudflare source needs the publisher's session id, e.g. --from cloudflare:<sessionId> (printed by the cloudflare sink).");
        }

        string? appId = options.CloudflareAppId ?? Environment.GetEnvironmentVariable("CLOUDFLARE_APPID");
        string? token = options.Token ?? Environment.GetEnvironmentVariable("CLOUDFLARE_API_TOKEN");

        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(token))
        {
            throw new EdgeException(
                "The cloudflare source needs an app ID and API token (--app-id/--token or " +
                "CLOUDFLARE_APPID/CLOUDFLARE_API_TOKEN).");
        }

        return new CloudflareSourceNode(appId!, token!, rest!, ResolveReceiveVideoFormats(options), options.TimeoutSeconds, logger);
    }

    /// <summary>
    /// Builds a livekit: source: subscribe to a LiveKit room and emit the received media. The room is the
    /// edge's "rest" and is required (you must name the room to subscribe to). Credentials resolve the
    /// same way as the sink (--url/--api-key/--api-secret or the LIVEKIT_* environment variables).
    /// </summary>
    private static ISourceNode CreateLiveKitSource(string? rest, EdgeOptions options, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(rest))
        {
            throw new EdgeException("The livekit source needs a room name, e.g. --from livekit:my-room.");
        }

        string? url = options.LiveKitUrl ?? Environment.GetEnvironmentVariable("LIVEKIT_WEBSOCKET_URL");
        string? apiKey = options.LiveKitApiKey ?? Environment.GetEnvironmentVariable("LIVEKIT_API_KEY");
        string? apiSecret = options.LiveKitApiSecret ?? Environment.GetEnvironmentVariable("LIVEKIT_API_SECRET");

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret))
        {
            throw new EdgeException(
                "The livekit source needs a URL, API key and API secret (--url/--api-key/--api-secret or " +
                "LIVEKIT_WEBSOCKET_URL/LIVEKIT_API_KEY/LIVEKIT_API_SECRET).");
        }

        return new LiveKitSourceNode(url!, apiKey!, apiSecret!, rest!, ResolveReceiveVideoFormats(options), options.TimeoutSeconds, logger);
    }

    /// <summary>
    /// Builds a browser: source. The "rest" is an optional port (as for the web sink); the canvas
    /// resolution comes from --browser-size and the frame rate from --fps. When --video-codec pins a
    /// codec it is pinned on BOTH ends - our answer offers only it, and the page pins it with
    /// setCodecPreferences - so the graph carries that codec or the run fails rather than quietly
    /// negotiating something else.
    /// </summary>
    private static ISourceNode CreateBrowserSource(string? rest, EdgeOptions options, ILogger logger)
    {
        int port = 8080;
        if (!string.IsNullOrWhiteSpace(rest))
        {
            if (!int.TryParse(rest, out port) || port < 1 || port > 65535)
            {
                throw new EdgeException($"The browser source port '{rest}' is not a valid port number (1-65535), e.g. --from browser:8080.");
            }
        }

        if (!VideoPresets.TryResolveSize(options.BrowserSize, options.BrowserSize, out int width, out int height,
                out string? sizeError, "--browser-size"))
        {
            throw new EdgeException(sizeError!);
        }

        // Pinning only our end would let the browser pick a different codec and make the result
        // meaningless, so a codec the page cannot name to the browser has to be an error here.
        string? browserMimeType = null;
        if (!string.IsNullOrWhiteSpace(options.VideoCodec))
        {
            browserMimeType = BrowserTestPage.TryGetMimeType(options.VideoCodec);
            if (browserMimeType == null)
            {
                throw new EdgeException(
                    $"The browser source cannot pin {CodecSelection.VIDEO_OPTION} '{options.VideoCodec!.Trim()}' in the browser. " +
                    "Use one of: vp8, vp9, h264, h265, av1.");
            }
        }

        return new BrowserSourceNode(port, width, height, options.Fps, browserMimeType,
            ResolveReceiveVideoFormats(options), options.OpenBrowser, options.TimeoutSeconds, logger);
    }

    /// <summary>Resolves the verb's --audio-codec to a format, throwing <see cref="EdgeException"/> if invalid.</summary>
    private static AudioFormat ResolveAudioFormat(EdgeOptions options)
    {
        if (!RouteAudio.TryResolveCodec(options.AudioCodec, out var format, out string? error))
        {
            throw new EdgeException(error!);
        }
        return format;
    }

    /// <summary>
    /// The single video format a send-only edge offers: the verb's --video-codec when it was given,
    /// otherwise H264, the codec these edges have always sent.
    /// </summary>
    private static VideoFormat ResolveSendVideoFormat(EdgeOptions options)
        => ResolveVideoFormat(options) ?? RouteVideoFormats.H264;

    /// <summary>
    /// What a receive-only edge offers: just the --video-codec when it was given, so negotiating
    /// anything else fails the run, otherwise every codec the library supports.
    /// </summary>
    private static List<VideoFormat> ResolveReceiveVideoFormats(EdgeOptions options)
        => ResolveVideoFormat(options) is { } format ? new List<VideoFormat> { format } : RouteVideoFormats.All();

    /// <summary>Resolves the verb's --video-codec, null when it was not given, throwing if invalid.</summary>
    private static VideoFormat? ResolveVideoFormat(EdgeOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.VideoCodec))
        {
            return null;
        }
        if (!RouteVideo.TryResolveCodec(options.VideoCodec, out var format, out string? error))
        {
            throw new EdgeException(error!);
        }
        return format;
    }

    public static ISinkNode CreateSink(string spec, EdgeOptions options, ILogger logger)
    {
        var (scheme, rest) = Split(spec);

        switch (scheme)
        {
            case "whip":
                if (string.IsNullOrWhiteSpace(rest))
                {
                    throw new EdgeException("The whip sink needs a URL, e.g. --to whip:http://host/whip.");
                }
                if (!Uri.TryCreate(rest, UriKind.Absolute, out var whipUri) ||
                    (whipUri.Scheme != Uri.UriSchemeHttp && whipUri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new EdgeException($"Could not parse the whip sink '{rest}' as an HTTP or HTTPS URL.");
                }
                return new WhipSinkNode(rest!, ResolveAudioFormat(options), ResolveSendVideoFormat(options), options.Token, options.TimeoutSeconds, logger);

            case "web":
                // Self-hosting WHEP server: bind a local HTTP listener that serves a player page and
                // answers browser offers. The spec is an optional port ("web" or "web:8080").
                int port = 8080;
                if (!string.IsNullOrWhiteSpace(rest))
                {
                    if (!int.TryParse(rest, out port) || port < 1 || port > 65535)
                    {
                        throw new EdgeException($"The web sink port '{rest}' is not a valid port number (1-65535), e.g. --to web:8080.");
                    }
                }
                return new WebSinkNode(port, ResolveAudioFormat(options), ResolveSendVideoFormat(options), options.Token, options.OpenBrowser, logger, options.Relay);

            case "livekit":
                return CreateLiveKitSink(rest, options, logger);

            case "cloudflare":
                return CreateCloudflareSink(options, logger);

            case "sip":
            case "sips":
                if (string.IsNullOrWhiteSpace(rest))
                {
                    throw new EdgeException("The sip sink needs a destination, e.g. --to sip:bob@192.168.0.10:5060.");
                }
                // Unlike a source, a sink needs the scheme: a bare user@host is too easily a file name.
                return CreateSipSink(spec, options, logger);

            case "-:mkv":
            case "term":
                // Video + audio muxed into a live Matroska stream on stdout, e.g. | mpv -. One-way, "term"
                // is the same thing: it only opens the microphone in a two-way route.
                return new MatroskaSinkNode(null, spec, logger);

            default:
                // A .mkv file gets video + audio in Matroska rather than the raw video bitstream.
                if (spec.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
                {
                    return new MatroskaSinkNode(spec, spec, logger);
                }

                // Anything else is a VideoSink spec: a file path, "play", "null" or "-".
                var sink = VideoSink.Create(spec, logger, out string? error);
                if (error != null)
                {
                    throw new EdgeException(error);
                }
                return new VideoSinkNode(sink, spec);
        }
    }

    /// <summary>
    /// Splits "scheme:rest" into its parts. A scheme must be at least two letters so a Windows drive
    /// path ("C:\out.ivf") is treated as a bare path, not a scheme. Anything without a scheme (a path,
    /// "play", "null", "-") comes back as (loweredSpec, null).
    /// </summary>
    private static (string scheme, string? rest) Split(string spec)
    {
        int colon = spec.IndexOf(':');
        if (colon >= 2 && spec[..colon].All(char.IsLetter))
        {
            return (spec[..colon].ToLowerInvariant(), spec[(colon + 1)..]);
        }
        return (spec.ToLowerInvariant(), null);
    }
}
