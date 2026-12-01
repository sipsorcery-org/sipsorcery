//-----------------------------------------------------------------------------
// Filename: CartoonFaceRendererTests.cs
//
// Description: Tests for the Avatars package's cartoon face: the mouth opens
// with a loud voice and shuts when it stops, a voice cut off before its frame
// leaves no trace, and it draws at any frame size.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Threading;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public sealed class CartoonFaceRendererTests
{
    private const int WIDTH = 320;
    private const int HEIGHT = 240;
    private const int AUDIO_RATE = 16000;

    // The inside of the mouth, which nothing else in the face uses, as BGR.
    private const byte INSIDE_B = 0x28, INSIDE_G = 0x1e, INSIDE_R = 0x6e;

    [Fact]
    public void DrawsBgraFramesOfTheConfiguredSize()
    {
        using var face = new CartoonFaceRenderer(encoder: null, Options());
        (int Width, int Height, byte[] Sample, VideoPixelFormatsEnum Format) frame = (0, 0, Array.Empty<byte>(), default);
        face.OnVideoSourceRawSample += (duration, width, height, sample, format) => frame = (width, height, sample, format);

        face.RenderNow();

        Assert.Equal((WIDTH, HEIGHT, VideoPixelFormatsEnum.Bgra), (frame.Width, frame.Height, frame.Format));
        Assert.Equal(WIDTH * HEIGHT * 4, frame.Sample.Length);
        Assert.False(face.PacesAudioInternally);
    }

    [Fact]
    public void LoudVoiceOpensTheMouthAndItShutsWhenTheVoiceStops()
    {
        int shut = InsideOfMouth(FirstFrame(speak: false, abort: false));

        using var face = new CartoonFaceRenderer(encoder: null, Options());
        byte[] latest = Array.Empty<byte>();
        face.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;

        face.BeginSpeech();
        face.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
        face.RenderNow();
        int open = InsideOfMouth(latest);

        // Past the hold on the last window of audio, the mouth eases shut.
        Thread.Sleep(300);
        face.RenderNow();
        int shutAgain = InsideOfMouth(latest);

        Assert.True(open > shut + 200, $"The mouth didn't open: {shut} pixels of its inside shut, {open} open.");
        Assert.True(shutAgain < open / 4, $"The mouth didn't shut: {open} pixels of its inside open, {shutAgain} after.");
    }

    [Fact]
    public void AbortSpeechDropsTheVoiceNotYetShown()
    {
        var silent = FirstFrame(speak: false, abort: false);
        var aborted = FirstFrame(speak: true, abort: true);

        Assert.Equal(silent, aborted);
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(16, 12)]
    [InlineData(240, 320)]
    [InlineData(642, 482)]
    [InlineData(1280, 720)]
    public void DrawsAtAnySize(int width, int height)
    {
        using var face = new CartoonFaceRenderer(encoder: null, new AvatarRendererOptions { Width = width, Height = height });
        string? error = null;
        int frames = 0;
        face.OnVideoSourceRawSample += (duration, w, h, sample, format) => frames++;
        face.OnVideoSourceError += e => error = e;

        face.BeginSpeech();
        for (int i = 0; i < 100; i++)
        {
            face.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
            face.RenderNow();
        }

        Assert.Null(error);
        Assert.Equal(100, frames);
    }

    private static AvatarRendererOptions Options() => new() { Width = WIDTH, Height = HEIGHT };

    // A new face's first frame, which is always drawn a frame's interval on from the start.
    private static byte[] FirstFrame(bool speak, bool abort)
    {
        using var face = new CartoonFaceRenderer(encoder: null, Options());
        byte[] frame = Array.Empty<byte>();
        face.OnVideoSourceRawSample += (duration, width, height, sample, format) => frame = (byte[])sample.Clone();

        if (speak)
        {
            face.BeginSpeech();
            face.PushAudio(TestAudio.Tone(40, AUDIO_RATE, amplitude: 16000), AUDIO_RATE);
        }
        if (abort)
        {
            face.AbortSpeech();
        }
        face.RenderNow();
        return frame;
    }

    // The pixels wholly inside the mouth, between the teeth and the tongue.
    private static int InsideOfMouth(byte[] bgra)
    {
        int count = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            if (bgra[i] == INSIDE_B && bgra[i + 1] == INSIDE_G && bgra[i + 2] == INSIDE_R)
            {
                count++;
            }
        }
        return count;
    }
}
