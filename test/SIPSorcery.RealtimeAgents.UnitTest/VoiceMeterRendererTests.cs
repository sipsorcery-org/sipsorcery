//-----------------------------------------------------------------------------
// Filename: VoiceMeterRendererTests.cs
//
// Description: Tests for the Avatars package's voice meter: the bar opens with
// the voice's level, the strip keeps the recent levels, and it draws at any
// frame size.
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
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public sealed class VoiceMeterRendererTests
{
    private const int WIDTH = 160;
    private const int HEIGHT = 120;
    private const int AUDIO_RATE = 16000;

    // The meter's luma values: the bar (and the newest strip column), and the older strip.
    private const byte MOUTH_Y = 134;
    private const byte STRIP_Y = 86;

    // The bar sits above this row, the strip below it.
    private const int STRIP_ROW = HEIGHT * 3 / 4;

    [Fact]
    public void DrawsI420FramesOfTheConfiguredSize()
    {
        using var meter = new VoiceMeterRenderer(encoder: null, Options());
        (int Width, int Height, byte[] Sample, VideoPixelFormatsEnum Format) frame = (0, 0, Array.Empty<byte>(), default);
        meter.OnVideoSourceRawSample += (duration, width, height, sample, format) => frame = (width, height, sample, format);

        meter.RenderNow();

        Assert.Equal((WIDTH, HEIGHT, VideoPixelFormatsEnum.I420), (frame.Width, frame.Height, frame.Format));
        Assert.Equal(WIDTH * HEIGHT * 3 / 2, frame.Sample.Length);
        Assert.False(meter.PacesAudioInternally);
    }

    [Fact]
    public void LoudVoiceOpensTheBarAndSilenceShutsIt()
    {
        using var meter = new VoiceMeterRenderer(encoder: null, Options());
        byte[] latest = Array.Empty<byte>();
        meter.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;

        meter.RenderNow();
        int shut = Count(latest, MOUTH_Y, 0, STRIP_ROW);

        meter.BeginSpeech();
        meter.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
        meter.RenderNow();
        int open = Count(latest, MOUTH_Y, 0, STRIP_ROW);

        meter.RenderNow();
        int shutAgain = Count(latest, MOUTH_Y, 0, STRIP_ROW);

        Assert.True(shut > 0, "There's no shut bar.");
        Assert.True(open > shut * 10, $"The bar didn't open: {shut} pixels shut, {open} open.");
        Assert.Equal(shut, shutAgain);
    }

    [Fact]
    public void TheStripKeepsTheRecentLevels()
    {
        using var meter = new VoiceMeterRenderer(encoder: null, Options());
        byte[] latest = Array.Empty<byte>();
        meter.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;

        meter.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
        meter.RenderNow();
        int newest = Count(latest, MOUTH_Y, STRIP_ROW, HEIGHT);
        Assert.True(newest > 0, "The newest level isn't on the strip.");

        // A silent frame later the loud level has moved one column left, into the older colour.
        meter.RenderNow();
        Assert.Equal(newest, Count(latest, STRIP_Y, STRIP_ROW, HEIGHT));
        Assert.Equal(0, Count(latest, MOUTH_Y, STRIP_ROW, HEIGHT));
    }

    [Fact]
    public void EndSpeechDropsTheLevelNotYetDrawn()
    {
        using var meter = new VoiceMeterRenderer(encoder: null, Options());
        byte[] latest = Array.Empty<byte>();
        meter.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;

        meter.RenderNow();
        int shut = Count(latest, MOUTH_Y, 0, STRIP_ROW);

        meter.BeginSpeech();
        meter.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
        meter.AbortSpeech();
        meter.RenderNow();

        Assert.Equal(shut, Count(latest, MOUTH_Y, 0, STRIP_ROW));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(16, 12)]
    [InlineData(642, 482)]
    [InlineData(1280, 720)]
    public void DrawsAtAnySize(int width, int height)
    {
        using var meter = new VoiceMeterRenderer(encoder: null, new AvatarRendererOptions { Width = width, Height = height });
        string? error = null;
        int frames = 0;
        meter.OnVideoSourceRawSample += (duration, w, h, sample, format) => frames++;
        meter.OnVideoSourceError += e => error = e;

        meter.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
        for (int i = 0; i < 100; i++)
        {
            meter.RenderNow();
        }

        Assert.Null(error);
        Assert.Equal(100, frames);
    }

    private static AvatarRendererOptions Options() => new() { Width = WIDTH, Height = HEIGHT };

    // The luma pixels of one value between two rows.
    private static int Count(byte[] i420, byte luma, int fromRow, int toRow)
    {
        int count = 0;
        for (int i = fromRow * WIDTH; i < toRow * WIDTH; i++)
        {
            if (i420[i] == luma)
            {
                count++;
            }
        }
        return count;
    }
}
