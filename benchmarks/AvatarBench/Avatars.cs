//-----------------------------------------------------------------------------
// Filename: Avatars.cs
//
// Description: What the bench can put on a call: the avatars (WebRTCMaxHeadroom's
// cartoon and Wav2Lip head, brought onto the RealtimeAgents seam by BenchAvatar, and
// the Avatars package's VRM and voice meter baseline) and the video encoders, each
// measured as it runs.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;

namespace AvatarBench;

/// <summary>An avatar the page can pick. No <see cref="Create"/> means a voice with no face.</summary>
public sealed record AvatarOption(string Id, string Name, string Description, Func<IVideoEncoder, BenchAvatar>? Create)
{
    public string? Unavailable { get; set; }
}

/// <summary>A video codec and the library that encodes it.</summary>
public sealed record VideoOption(string Id, string Name, VideoCodecsEnum Codec, Func<IVideoEncoder> Create)
{
    public string? Unavailable { get; set; }
}

public static class Catalog
{
    private const int BITRATE_KBPS = 1000;

    /// <param name="vrm">The VRM avatar's model, loaded on first use; null if its file isn't there.</param>
    /// <param name="vrmUnavailable">Why there's no VRM avatar, when there isn't.</param>
    public static List<AvatarOption> Avatars(Lazy<GlbAvatarModel>? vrm, string? vrmUnavailable, ILoggerFactory loggerFactory) =>
    [
        new("cartoon", "Cartoon", "SkiaSharp-drawn, its mouth picked from the voice's loudness as it plays (reacts at once).",
            encoder => new BenchAvatar(new demo.MaxHeadroomVideoSource(encoder))),
        new("wav2lip", "Wav2Lip", "A photo's mouth redrawn by the Wav2Lip model (onnxruntime), buffering the audio and pacing itself.",
            encoder =>
            {
                var renderer = new demo.Wav2LipAvatarRenderer(encoder);
                // Its BeginSpeech drops the buffered audio, which is what an abort needs.
                return new BenchAvatar(renderer, abort: () => { renderer.BeginSpeech(); renderer.EndSpeech(); });
            })
        {
            Unavailable = demo.Wav2LipAvatarRenderer.FilesPresent() ? null
                : "Its model or persona isn't on disk (WAV2LIP_ONNX, NEURAL_PERSONA; see WebRTCMaxHeadroom's README).",
        },
        new("vrm", "VRM · CPU", "A VRM avatar drawn in process by the Avatars package's CPU rasterizer, its mouth opened by the voice's loudness as it plays (reacts at once).",
            encoder => new BenchAvatar(new GlbAvatarRenderer(vrm!.Value, encoder, new AvatarRendererOptions { LoggerFactory = loggerFactory })))
        {
            Unavailable = vrmUnavailable,
        },
        new("voice", "Voice meter", "The voice's level as a bar that opens like a mouth, over a strip of the last 3 s. It costs next to nothing to draw, so it's the baseline: any offset it shows is the video path's own.",
            encoder => new BenchAvatar(new VoiceMeterRenderer(encoder, new AvatarRendererOptions { LoggerFactory = loggerFactory }))),
        new("godot", "Godot", "An engine-hosted face: the Godot prototype sends its own video.", null)
        {
            Unavailable = "It owns its WebRTC and playout; it needs porting onto IAvatarMouth before the bench can drive it.",
        },
    ];

    public static List<VideoOption> Videos(string? ffmpegUnavailable) =>
    [
        new("vp9-net", "VP9 · vp9.net", VideoCodecsEnum.VP9,
            () => new SIPSorcery.VP9.VP9Codec(targetBitrateKbps: BITRATE_KBPS, keyFrameInterval: 100)),
        new("h264-ffmpeg", "H264 · FFmpeg", VideoCodecsEnum.H264, CreateFFmpeg) { Unavailable = ffmpegUnavailable },
        new("vp9-ffmpeg", "VP9 · FFmpeg", VideoCodecsEnum.VP9, CreateFFmpeg) { Unavailable = ffmpegUnavailable },
    ];

    private static IVideoEncoder CreateFFmpeg()
    {
        var encoder = new FFmpegVideoEncoder();
        encoder.SetBitrate(BITRATE_KBPS * 1000, null, null, null);
        return encoder;
    }
}

/// <summary>Values over a sliding window, for rates and timings.</summary>
public sealed class Rolling
{
    private readonly long _windowTicks;
    private readonly Queue<(long At, double Value)> _samples = new();
    private long _firstAt = -1;
    private long _total;

    public Rolling(TimeSpan window)
    {
        _windowTicks = (long)(window.TotalSeconds * Stopwatch.Frequency);
    }

    public long Total => Interlocked.Read(ref _total);

    public void Add(double value)
    {
        long now = Stopwatch.GetTimestamp();
        lock (_samples)
        {
            if (_firstAt < 0)
            {
                _firstAt = now;
            }
            _samples.Enqueue((now, value));
            Trim(now);
        }
        Interlocked.Increment(ref _total);
    }

    public Summary Snapshot()
    {
        long now = Stopwatch.GetTimestamp();
        double[] values;
        double seconds;
        lock (_samples)
        {
            Trim(now);
            values = _samples.Select(s => s.Value).ToArray();
            seconds = _firstAt < 0 ? 0 : Math.Min(_windowTicks, now - _firstAt) / (double)Stopwatch.Frequency;
        }

        if (values.Length == 0)
        {
            return default;
        }

        Array.Sort(values);
        return new Summary(
            values.Length,
            values.Average(),
            values[Math.Min(values.Length - 1, (int)(values.Length * 0.95))],
            values[^1],
            values.Sum(),
            seconds > 0.2 ? values.Length / seconds : 0,
            seconds > 0.2 ? values.Sum() / seconds : 0);
    }

    private void Trim(long now)
    {
        while (_samples.Count > 0 && now - _samples.Peek().At > _windowTicks)
        {
            _samples.Dequeue();
        }
    }
}

public readonly record struct Summary(int Count, double Avg, double P95, double Max, double Sum, double PerSecond, double SumPerSecond);

/// <summary>An encoder that times each frame it encodes.</summary>
public sealed class TimingVideoEncoder : IVideoEncoder
{
    private readonly IVideoEncoder _inner;

    public TimingVideoEncoder(IVideoEncoder inner)
    {
        _inner = inner;
    }

    public Rolling EncodeMs { get; } = new(TimeSpan.FromSeconds(3));

    public Rolling Bytes { get; } = new(TimeSpan.FromSeconds(3));

    public List<VideoFormat> SupportedFormats => _inner.SupportedFormats;

    public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
    {
        long start = Stopwatch.GetTimestamp();
        var encoded = _inner.EncodeVideo(width, height, sample, pixelFormat, codec);
        Record(start, encoded);
        return encoded;
    }

    public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec)
    {
        long start = Stopwatch.GetTimestamp();
        var encoded = _inner.EncodeVideoFaster(rawImage, codec);
        Record(start, encoded);
        return encoded;
    }

    public void ForceKeyFrame() => _inner.ForceKeyFrame();

    public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
        _inner.DecodeVideo(encodedSample, pixelFormat, codec);

    public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
        _inner.DecodeVideoFaster(encodedSample, pixelFormat, codec);

    public void Dispose() => _inner.Dispose();

    private void Record(long start, byte[]? encoded)
    {
        EncodeMs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (encoded != null)
        {
            Bytes.Add(encoded.Length);
        }
    }
}

/// <summary>
/// An avatar as the bench runs it: a RealtimeAgents renderer, or one of
/// WebRTCMaxHeadroom's brought onto that seam (the same mouth calls, plus
/// <see cref="AbortSpeech"/>, which the example's interface lacks). Counts the
/// frames the renderer sends.
/// </summary>
public sealed class BenchAvatar : SIPSorcery.RealtimeAgents.IAvatarRenderer
{
    private readonly IVideoSource _inner;
    private readonly SIPSorcery.RealtimeAgents.IAvatarMouth _mouth;
    private readonly IDisposable _owner;
    private long _lastFrameAt;

    /// <param name="inner">The renderer.</param>
    /// <param name="abort">Drops buffered speech and closes the mouth; EndSpeech if null (a mouth that buffers nothing).</param>
    public BenchAvatar(demo.IAvatarRenderer inner, Action? abort = null)
        : this(inner, new DemoMouth(inner, abort ?? inner.EndSpeech), inner)
    {
    }

    public BenchAvatar(SIPSorcery.RealtimeAgents.IAvatarRenderer inner)
        : this(inner, inner, inner)
    {
    }

    private BenchAvatar(IVideoSource inner, SIPSorcery.RealtimeAgents.IAvatarMouth mouth, IDisposable owner)
    {
        _inner = inner;
        _mouth = mouth;
        _owner = owner;
        _inner.OnVideoSourceEncodedSample += Relay;
    }

    /// <summary>The gap before each frame, in milliseconds.</summary>
    public Rolling FrameGaps { get; } = new(TimeSpan.FromSeconds(3));

    public int Aborts { get; private set; }

    public bool PacesAudioInternally => _mouth.PacesAudioInternally;

    public void BeginSpeech() => _mouth.BeginSpeech();

    public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => _mouth.PushAudio(pcm16, sampleRateHz);

    public void EndSpeech() => _mouth.EndSpeech();

    public void AbortSpeech()
    {
        Aborts++;
        _mouth.AbortSpeech();
    }

    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;

    public event RawVideoSampleDelegate? OnVideoSourceRawSample
    {
        add => _inner.OnVideoSourceRawSample += value;
        remove => _inner.OnVideoSourceRawSample -= value;
    }

    public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster
    {
        add => _inner.OnVideoSourceRawSampleFaster += value;
        remove => _inner.OnVideoSourceRawSampleFaster -= value;
    }

    public event SourceErrorDelegate? OnVideoSourceError
    {
        add => _inner.OnVideoSourceError += value;
        remove => _inner.OnVideoSourceError -= value;
    }

    public Task PauseVideo() => _inner.PauseVideo();

    public Task ResumeVideo() => _inner.ResumeVideo();

    public Task StartVideo() => _inner.StartVideo();

    public Task CloseVideo() => _inner.CloseVideo();

    public List<VideoFormat> GetVideoSourceFormats() => _inner.GetVideoSourceFormats();

    public void SetVideoSourceFormat(VideoFormat videoFormat) => _inner.SetVideoSourceFormat(videoFormat);

    public void RestrictFormats(Func<VideoFormat, bool> filter) => _inner.RestrictFormats(filter);

    public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) =>
        _inner.ExternalVideoSourceRawSample(durationMilliseconds, width, height, sample, pixelFormat);

    public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) =>
        _inner.ExternalVideoSourceRawSampleFaster(durationMilliseconds, rawImage);

    public void ForceKeyFrame() => _inner.ForceKeyFrame();

    public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;

    public bool IsVideoSourcePaused() => _inner.IsVideoSourcePaused();

    public void Dispose()
    {
        _inner.OnVideoSourceEncodedSample -= Relay;
        _owner.Dispose();
    }

    private void Relay(uint durationRtpUnits, byte[] sample)
    {
        long now = Stopwatch.GetTimestamp();
        long last = Interlocked.Exchange(ref _lastFrameAt, now);
        if (last != 0)
        {
            FrameGaps.Add((now - last) * 1000.0 / Stopwatch.Frequency);
        }
        OnVideoSourceEncodedSample?.Invoke(durationRtpUnits, sample);
    }

    /// <summary>The example's mouth, with the abort its interface lacks.</summary>
    private sealed class DemoMouth(demo.IAvatarMouth inner, Action abort) : SIPSorcery.RealtimeAgents.IAvatarMouth
    {
        public bool PacesAudioInternally => inner.PacesAudioInternally;

        public void BeginSpeech() => inner.BeginSpeech();

        public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => inner.PushAudio(pcm16, sampleRateHz);

        public void EndSpeech() => inner.EndSpeech();

        public void AbortSpeech() => abort();
    }
}
