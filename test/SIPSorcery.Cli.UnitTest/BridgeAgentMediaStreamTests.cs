//-----------------------------------------------------------------------------
// Filename: BridgeAgentMediaStreamTests.cs
//
// Description: Unit tests for BridgeAgentMediaStream, the bridge's side of an
// AgentSession: agent speech out as 20 ms Opus frames, caller audio in as 48 kHz
// PCM, and the avatar's video out as H264.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Bridge;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.Media;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class BridgeAgentMediaStreamTests
{
    internal static short[] Tone(int samples, int rate = 48000, double hz = 440, short amplitude = 8000)
    {
        var pcm = new short[samples];
        for (int i = 0; i < samples; i++)
        {
            pcm[i] = (short)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate));
        }
        return pcm;
    }

    internal static byte[] OpusFrame(short[] pcm48k)
    {
        using var encoder = new AudioEncoder(includeOpus: true);
        return encoder.EncodeAudio(pcm48k, AudioCommonlyUsedFormats.OpusWebRTC);
    }

    [Fact]
    public void Speech_goes_out_as_20ms_opus_frames()
    {
        var sent = new List<MediaFrame>();
        using var stream = new BridgeAgentMediaStream(sent.Add, hasVideo: false, NullLogger.Instance);

        stream.SendAudio(new AudioSegment(Tone(960), 48000));
        stream.SendAudio(new AudioSegment(Tone(1500), 48000));   // One frame and 540 samples over.
        stream.SendAudio(new AudioSegment(Tone(420), 48000));    // ...which this completes.

        Assert.Equal(3, sent.Count);
        Assert.All(sent, f =>
        {
            Assert.Equal(MediaKind.Audio, f.Kind);
            Assert.Equal(AudioCodecsEnum.OPUS, f.AudioFormat.Codec);
            Assert.Equal(960u, f.DurationRtpUnits);
            Assert.NotEmpty(f.Payload);
        });
        Assert.Equal(new uint[] { 960, 1920, 2880 }, sent.Select(f => f.RtpTimestamp));
    }

    [Fact]
    public void Speech_at_another_rate_is_dropped()
    {
        var sent = new List<MediaFrame>();
        using var stream = new BridgeAgentMediaStream(sent.Add, hasVideo: false, NullLogger.Instance);

        stream.SendAudio(new AudioSegment(Tone(320, 16000), 16000));

        Assert.Empty(sent);
        Assert.Equal(48000, stream.OutputSampleRateHz);
    }

    [Fact]
    public void Caller_opus_is_raised_as_48k_pcm()
    {
        using var stream = new BridgeAgentMediaStream(_ => { }, hasVideo: false, NullLogger.Instance);
        var received = new List<AudioSegment>();
        stream.OnAudioReceived += received.Add;

        stream.Receive(MediaFrame.ForAudio(OpusFrame(Tone(960)), 960, 960, AudioCommonlyUsedFormats.OpusWebRTC));
        stream.Receive(MediaFrame.ForVideo(new byte[] { 1, 2, 3 }, 0, RouteVideoFormats.H264));   // Not audio: ignored.

        var segment = Assert.Single(received);
        Assert.Equal(48000, segment.SampleRateHz);
        Assert.Equal(960, segment.Pcm16.Length);
    }

    [Fact]
    public void Without_video_the_avatar_is_refused()
    {
        using var stream = new BridgeAgentMediaStream(_ => { }, hasVideo: false, NullLogger.Instance);

        Assert.Equal(AgentMediaCapabilities.AudioOnly, stream.Capabilities);
        Assert.False(stream.SetVideoSource(new FakeVideoSource()));
    }

    [Fact]
    public void Avatar_video_goes_out_as_h264()
    {
        var sent = new List<MediaFrame>();
        using var stream = new BridgeAgentMediaStream(sent.Add, hasVideo: true, NullLogger.Instance);
        var source = new FakeVideoSource();

        Assert.True(stream.Capabilities.HasFlag(AgentMediaCapabilities.Video));
        Assert.True(stream.SetVideoSource(source));
        Assert.Equal(VideoCodecsEnum.H264, source.Selected?.Codec);
        Assert.All(source.GetVideoSourceFormats(), f => Assert.Equal(VideoCodecsEnum.H264, f.Codec));

        source.Emit(3600, new byte[] { 0, 0, 0, 1, 0x65 });
        source.Emit(3600, new byte[] { 0, 0, 0, 1, 0x41 });

        Assert.Equal(2, sent.Count);
        Assert.All(sent, f => Assert.Equal(MediaKind.Video, f.Kind));
        Assert.Equal(new uint[] { 3600, 7200 }, sent.Select(f => f.RtpTimestamp));

        // Taken off: no more frames.
        Assert.True(stream.SetVideoSource(null));
        source.Emit(3600, new byte[] { 0, 0, 0, 1, 0x41 });
        Assert.Equal(2, sent.Count);
    }

    /// <summary>A video source the test drives by hand.</summary>
    internal sealed class FakeVideoSource : IVideoSource
    {
        private List<VideoFormat> _formats = new()
        {
            new VideoFormat(VideoCodecsEnum.VP8, 96),
            RouteVideoFormats.H264,
        };

        public VideoFormat? Selected { get; private set; }

        public event EncodedSampleDelegate? OnVideoSourceEncodedSample;
#pragma warning disable CS0067 // Not raised by the fake.
        public event RawVideoSampleDelegate? OnVideoSourceRawSample;
        public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster;
        public event SourceErrorDelegate? OnVideoSourceError;
#pragma warning restore CS0067

        public void Emit(uint duration, byte[] sample) => OnVideoSourceEncodedSample?.Invoke(duration, sample);

        public Task PauseVideo() => Task.CompletedTask;
        public Task ResumeVideo() => Task.CompletedTask;
        public Task StartVideo() => Task.CompletedTask;
        public Task CloseVideo() => Task.CompletedTask;
        public List<VideoFormat> GetVideoSourceFormats() => _formats;
        public void SetVideoSourceFormat(VideoFormat videoFormat) => Selected = videoFormat;
        public void RestrictFormats(Func<VideoFormat, bool> filter) => _formats = _formats.Where(filter).ToList();
        public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) { }
        public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) { }
        public void ForceKeyFrame() { }
        public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;
        public bool IsVideoSourcePaused() => false;
    }
}
