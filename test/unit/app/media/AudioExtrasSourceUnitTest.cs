//-----------------------------------------------------------------------------
// Filename: AudioExtrasSourceUnitTest.cs
//
// Description: Unit tests for the AudioExtrasSource.
//
// Author(s):
// Claude Code
//
// History:
// 10 Dec 2026  Claude Code    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Media.UnitTests;

[Trait("Category", "unit")]
public class AudioExtrasSourceUnitTest
{
    /// <summary>
    /// Every frame of a stream is sent once, in order, each with one frame's duration.
    /// </summary>
    [Fact]
    public async Task SendAudioFromStream_SendsEveryFrameOnceInOrder()
    {
        const int FRAMES = 25;              // Half a second of 20 ms frames.
        const int SAMPLES_PER_FRAME = 160;  // 20 ms at 8 kHz.

        // Each frame holds one sample value, different for every frame, so the order can be checked.
        var pcm = new byte[FRAMES * SAMPLES_PER_FRAME * 2];
        for (int i = 0; i < FRAMES * SAMPLES_PER_FRAME; i++)
        {
            short value = FrameValue(i / SAMPLES_PER_FRAME);
            pcm[2 * i] = (byte)value;
            pcm[2 * i + 1] = (byte)(value >> 8);
        }

        var format = new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU);
        var encoder = new AudioEncoder();
        var source = new AudioExtrasSource(encoder, new AudioSourceOptions { AudioSource = AudioSourcesEnum.None });
        source.SetAudioSourceFormat(format);
        var sent = new ConcurrentQueue<(uint Duration, byte[] Sample)>();
        source.OnAudioSourceEncodedSample += (duration, sample) => sent.Enqueue((duration, sample));

        await source.StartAudio();
        var send = source.SendAudioFromStream(new MemoryStream(pcm), AudioSamplingRatesEnum.Rate8KHz);
        Assert.Same(send, await Task.WhenAny(send, Task.Delay(10_000)));
        await source.CloseAudio();

        var frames = sent.ToArray();
        Assert.Equal(FRAMES, frames.Length);
        for (int f = 0; f < FRAMES; f++)
        {
            Assert.Equal((uint)SAMPLES_PER_FRAME, frames[f].Duration);
            var expected = encoder.EncodeAudio(Enumerable.Repeat(FrameValue(f), SAMPLES_PER_FRAME).ToArray(), format);
            Assert.Equal(expected, frames[f].Sample);
        }
    }

    private static short FrameValue(int frame) => (short)((frame + 1) * 1000);
}
