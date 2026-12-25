//-----------------------------------------------------------------------------
// Filename: AvatarRendererBaseTests.cs
//
// Description: Tests for AvatarRendererBase, the video-source half of an
// in-process avatar: when it draws and encodes, the durations it sends, that
// slow frames skip rather than queue, that a failure stops the video once, and
// that Dispose waits for a frame before freeing anything.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public sealed class AvatarRendererBaseTests
{
    private const int WIDTH = 32;
    private const int HEIGHT = 24;
    private const int FRAME_RATE = 25;
    private const int I420_LENGTH = WIDTH * HEIGHT * 3 / 2;

    private static AvatarRendererOptions Options() => new() { Width = WIDTH, Height = HEIGHT, FrameRate = FRAME_RATE };

    [Fact]
    public async Task DrawsNothingUntilSomeoneWantsTheVideo()
    {
        using var avatar = new TestAvatar(new FakeVideoEncoder(), Options());
        await avatar.StartVideo();
        await Task.Delay(150);
        Assert.Equal(0, avatar.Draws);

        int frames = 0;
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => Interlocked.Increment(ref frames);
        await TestAudio.WaitUntil(() => Volatile.Read(ref frames) >= 2, "two raw frames");
    }

    [Fact]
    public void EncodesOnlyOnceACodecIsNegotiated()
    {
        var encoder = new FakeVideoEncoder();
        using var avatar = new TestAvatar(encoder, Options());
        var samples = new List<byte[]>();
        avatar.OnVideoSourceEncodedSample += (duration, sample) => samples.Add(sample);

        avatar.RenderNow();
        Assert.Equal(0, avatar.Draws);

        Assert.Equal(encoder.SupportedFormats, avatar.GetVideoSourceFormats());
        avatar.SetVideoSourceFormat(encoder.SupportedFormats[0]);
        avatar.RenderNow();

        Assert.Equal(1, avatar.Draws);
        Assert.Single(samples);
        Assert.Equal((WIDTH, HEIGHT, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8), encoder.LastCall);
    }

    [Fact]
    public void RawFramesAreCopies()
    {
        using var avatar = new TestAvatar(encoder: null, Options());
        var frames = new List<(byte[] Sample, VideoPixelFormatsEnum Format, int Width, int Height)>();
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => frames.Add((sample, format, width, height));

        avatar.RenderNow();
        avatar.RenderNow();

        Assert.Equal(2, frames.Count);
        Assert.Equal((VideoPixelFormatsEnum.I420, WIDTH, HEIGHT), (frames[0].Format, frames[0].Width, frames[0].Height));
        Assert.Equal(I420_LENGTH, frames[0].Sample.Length);
        // The avatar draws each frame into the same buffer, numbering it; the first copy keeps its number.
        Assert.Equal(1, frames[0].Sample[0]);
        Assert.Equal(2, frames[1].Sample[0]);
        Assert.NotSame(avatar.Buffer, frames[1].Sample);
    }

    [Fact]
    public void DurationsFollowTheClock()
    {
        var encoder = new FakeVideoEncoder();
        using var avatar = new TestAvatar(encoder, Options());
        var durations = new List<uint>();
        avatar.OnVideoSourceEncodedSample += (duration, sample) => durations.Add(duration);
        avatar.SetVideoSourceFormat(encoder.SupportedFormats[0]);

        avatar.RenderNow();
        Thread.Sleep(100);
        avatar.RenderNow();

        // The first frame is a frame's worth of the 90 kHz clock; the next, the time that passed.
        Assert.Equal(new uint[] { 90000 / FRAME_RATE }, durations.Take(1));
        Assert.InRange(durations[1], 8500u, 14000u);
        Assert.Equal(TimeSpan.FromSeconds(1.0 / FRAME_RATE), avatar.Gaps[0]);
        Assert.InRange(avatar.Gaps[1].TotalMilliseconds, 95, 155);
    }

    [Fact]
    public void TheGapIsCappedAfterAStall()
    {
        using var avatar = new TestAvatar(encoder: null, Options());
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => { };

        avatar.RenderNow();
        Thread.Sleep(400);
        avatar.RenderNow();

        Assert.Equal(TimeSpan.FromMilliseconds(250), avatar.Gaps[1]);
    }

    [Fact]
    public async Task SlowFramesSkipRatherThanQueue()
    {
        using var avatar = new TestAvatar(encoder: null, Options()) { DrawTime = TimeSpan.FromMilliseconds(100) };
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => { };

        var running = Stopwatch.StartNew();
        await avatar.StartVideo();
        await Task.Delay(600);
        await avatar.CloseVideo();
        running.Stop();
        await Task.Delay(150);

        Assert.Equal(1, avatar.MostAtOnce);
        // A frame every 100 ms at best, not the one every 40 ms the timer asked for, for as long as it ran: on a busy
        // machine the delay is longer.
        Assert.InRange(avatar.Draws, 3, (int)(running.ElapsedMilliseconds / 100) + 2);
    }

    [Fact]
    public async Task AFailureStopsTheVideoAndIsReportedOnce()
    {
        using var avatar = new TestAvatar(encoder: null, Options()) { Fail = true };
        var errors = new List<string>();
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => { };
        avatar.OnVideoSourceError += error => { lock (errors) { errors.Add(error); } };

        await avatar.StartVideo();
        await TestAudio.WaitUntil(() => { lock (errors) { return errors.Count > 0; } }, "the error");
        await Task.Delay(200);

        Assert.Equal(new[] { "The test avatar broke." }, errors);
        Assert.Equal(1, avatar.Draws);

        await avatar.ResumeVideo();
        await Task.Delay(150);
        Assert.Equal(1, avatar.Draws);
    }

    [Fact]
    public void AFrameOfTheWrongSizeIsAFailure()
    {
        using var avatar = new TestAvatar(encoder: null, Options()) { Frame = () => new byte[10] };
        string? error = null;
        int frames = 0;
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => frames++;
        avatar.OnVideoSourceError += e => error = e;

        avatar.RenderNow();

        Assert.Equal(0, frames);
        Assert.Contains($"needs {I420_LENGTH}", error);
    }

    [Fact]
    public void NoFrameSendsNothing()
    {
        var encoder = new FakeVideoEncoder();
        using var avatar = new TestAvatar(encoder, Options()) { Frame = () => null };
        int frames = 0;
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => frames++;
        avatar.OnVideoSourceEncodedSample += (duration, sample) => frames++;
        avatar.SetVideoSourceFormat(encoder.SupportedFormats[0]);

        avatar.RenderNow();

        Assert.Equal(1, avatar.Draws);
        Assert.Equal(0, frames);
        Assert.Equal(0, encoder.Encodes);
    }

    [Fact]
    public async Task DisposeWaitsForTheFrameBeingEncodedThenFreesTheAvatarThenTheEncoder()
    {
        var encoder = new FakeVideoEncoder { EncodeTime = TimeSpan.FromMilliseconds(60) };
        var avatar = new TestAvatar(encoder, Options());
        avatar.OnVideoSourceEncodedSample += (duration, sample) => { };
        avatar.SetVideoSourceFormat(encoder.SupportedFormats[0]);
        await avatar.StartVideo();

        await TestAudio.WaitUntil(() => encoder.Encoding, "a frame being encoded");
        avatar.Dispose();
        avatar.Dispose();

        // The frame in flight finished encoding before anything was freed.
        Assert.Equal(new[] { "drawn", "encoded", "disposed" }, avatar.Events.TakeLast(3));
        Assert.Equal(1, avatar.Disposals);
        Assert.False(avatar.EncoderDisposedFirst);
        Assert.True(encoder.Disposed);
        Assert.False(encoder.DisposedWhileEncoding);

        // Nothing throws once it's gone.
        await avatar.PauseVideo();
        await avatar.ResumeVideo();
        await avatar.CloseVideo();
        await avatar.StartVideo();
    }

    [Fact]
    public async Task DisposeWaitsForTheFrameBeingDrawnAndSkipsItsEncode()
    {
        var encoder = new FakeVideoEncoder();
        var avatar = new TestAvatar(encoder, Options()) { DrawTime = TimeSpan.FromMilliseconds(60) };
        avatar.OnVideoSourceEncodedSample += (duration, sample) => { };
        avatar.SetVideoSourceFormat(encoder.SupportedFormats[0]);
        await avatar.StartVideo();

        await TestAudio.WaitUntil(() => avatar.Drawing, "a frame being drawn");
        int encodes = encoder.Encodes;
        avatar.Dispose();

        // The drawing finished before the avatar was freed, and a closed renderer sends nothing more.
        Assert.Equal(new[] { "drawn", "disposed" }, avatar.Events.TakeLast(2));
        Assert.Equal(encodes, encoder.Encodes);
        Assert.True(encoder.Disposed);
    }

    [Fact]
    public async Task PauseStopsTheFramesAndResumeRestartsThem()
    {
        using var avatar = new TestAvatar(encoder: null, Options());
        avatar.OnVideoSourceRawSample += (duration, width, height, sample, format) => { };
        await avatar.StartVideo();
        await TestAudio.WaitUntil(() => avatar.Draws >= 2, "two frames");

        await avatar.PauseVideo();
        await Task.Delay(60);
        int paused = avatar.Draws;
        await Task.Delay(200);

        Assert.True(avatar.IsVideoSourcePaused());
        Assert.Equal(paused, avatar.Draws);

        await avatar.ResumeVideo();
        await TestAudio.WaitUntil(() => avatar.Draws >= paused + 2, "two more frames");
        Assert.False(avatar.IsVideoSourcePaused());
    }

    [Fact]
    public void AbortSpeechIsEndSpeechUnlessOverridden()
    {
        using var avatar = new TestAvatar(encoder: null, Options());

        avatar.BeginSpeech();
        avatar.AbortSpeech();

        Assert.False(avatar.PacesAudioInternally);
        Assert.Equal(new[] { "begin", "end" }, avatar.Events);
    }

    [Fact]
    public void RestrictFormatsFiltersTheEncodersFormats()
    {
        using var avatar = new TestAvatar(new FakeVideoEncoder(), Options());

        avatar.RestrictFormats(format => format.Codec == VideoCodecsEnum.H264);

        Assert.Empty(avatar.GetVideoSourceFormats());
    }

    [Fact]
    public void RejectsAnUnknownPixelFormat()
    {
        Assert.Throws<ArgumentException>(() => new TestAvatar(null, Options(), (VideoPixelFormatsEnum)99));
    }

    [Theory]
    [InlineData(33, 24, 25)]
    [InlineData(32, -2, 25)]
    [InlineData(32, 24, 0)]
    [InlineData(32, 24, 61)]
    public void RejectsBadOptions(int width, int height, int frameRate)
    {
        var options = new AvatarRendererOptions { Width = width, Height = height, FrameRate = frameRate };

        Assert.Throws<ArgumentException>(() => new TestAvatar(null, options));
    }

    /// <summary>An avatar that numbers its frames and records what's done to it.</summary>
    private sealed class TestAvatar : AvatarRendererBase
    {
        private readonly FakeVideoEncoder? _encoder;
        private int _drawing;
        private int _draws;
        private int _mostAtOnce;

        public TestAvatar(FakeVideoEncoder? encoder, AvatarRendererOptions options, VideoPixelFormatsEnum format = VideoPixelFormatsEnum.I420)
            : base(encoder, format, options)
        {
            _encoder = encoder;
            Buffer = new byte[I420_LENGTH];
            if (encoder != null)
            {
                encoder.Encoded += () => Record("encoded");
            }
        }

        public byte[] Buffer { get; }

        public TimeSpan DrawTime { get; init; }

        public bool Fail { get; init; }

        public Func<byte[]?>? Frame { get; init; }

        public int Draws => Volatile.Read(ref _draws);

        public bool Drawing => Volatile.Read(ref _drawing) > 0;

        public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

        public List<TimeSpan> Gaps { get; } = new();

        public List<string> Events { get; } = new();

        public int Disposals { get; private set; }

        public bool EncoderDisposedFirst { get; private set; }

        public override void BeginSpeech() => Record("begin");

        public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => Record("push");

        public override void EndSpeech() => Record("end");

        protected override byte[]? DrawFrame(TimeSpan sinceLastFrame)
        {
            int atOnce = Interlocked.Increment(ref _drawing);
            InterlockedMax(ref _mostAtOnce, atOnce);
            try
            {
                int draws = Interlocked.Increment(ref _draws);
                lock (Gaps)
                {
                    Gaps.Add(sinceLastFrame);
                }
                if (DrawTime > TimeSpan.Zero)
                {
                    Thread.Sleep(DrawTime);
                }
                if (Fail)
                {
                    throw new InvalidOperationException("The test avatar broke.");
                }
                Buffer[0] = (byte)draws;
                Record("drawn");
                return Frame != null ? Frame() : Buffer;
            }
            finally
            {
                Interlocked.Decrement(ref _drawing);
            }
        }

        protected override void Dispose(bool disposing)
        {
            Disposals++;
            EncoderDisposedFirst = _encoder?.Disposed == true;
            Record("disposed");
        }

        private void Record(string what)
        {
            lock (Events)
            {
                Events.Add(what);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }
    }
}
