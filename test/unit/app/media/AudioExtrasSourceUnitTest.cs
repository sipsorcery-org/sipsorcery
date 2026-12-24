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
using System.Reflection;
using System.Threading;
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

    /// <summary>
    /// Closing the source, or changing it, waits for a read of the music stream to finish before closing the stream.
    /// The default music is read from memory the assembly is mapped to, and closing it part way through a read was an
    /// access violation that ended the process.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MusicStreamNotClosedDuringRead(bool closeSource)
    {
        var source = CreateMusicSource();
        var music = new BlockingReadStream();
        await source.StartAudio();
        SetMusicStream(source, music);

        Assert.True(music.Reading.Wait(10_000), "The music stream was not read.");

        var close = Task.Run(() =>
        {
            if (closeSource)
            {
                source.CloseAudio();
            }
            else
            {
                source.SetSource(AudioSourcesEnum.None);
            }
        });

        Assert.NotSame(close, await Task.WhenAny(close, Task.Delay(300)));
        Assert.False(music.IsClosed, "The music stream was closed during a read.");

        music.Release.Set();

        Assert.Same(close, await Task.WhenAny(close, Task.Delay(10_000)));
        Assert.True(music.IsClosed, "The music stream was not closed.");
        await source.CloseAudio();
    }

    /// <summary>
    /// A handler for a music sample can wait on another thread that's closing the source.
    /// </summary>
    [Fact]
    public async Task MusicSourceClosedByAnotherThreadDuringSampleEvent()
    {
        var source = CreateMusicSource();
        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.OnAudioSourceEncodedSample += (_, _) => closed.TrySetResult(Task.Run(() => source.CloseAudio()).Wait(5_000));

        await source.StartAudio();

        Assert.Same(closed.Task, await Task.WhenAny(closed.Task, Task.Delay(10_000)));
        Assert.True(await closed.Task, "Closing the source was blocked by the sample event.");
    }

    private static AudioExtrasSource CreateMusicSource()
    {
        var source = new AudioExtrasSource(new AudioEncoder(), new AudioSourceOptions { AudioSource = AudioSourcesEnum.Music });
        source.SetAudioSourceFormat(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU));
        return source;
    }

    private static void SetMusicStream(AudioExtrasSource source, Stream stream) =>
        typeof(AudioExtrasSource).GetField("_musicStreamReader", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(source, new BinaryReader(stream));

    /// <summary>
    /// A stream of silence whose reads wait to be released.
    /// </summary>
    private sealed class BlockingReadStream : MemoryStream
    {
        public readonly ManualResetEventSlim Reading = new ManualResetEventSlim();
        public readonly ManualResetEventSlim Release = new ManualResetEventSlim();

        public BlockingReadStream() : base(new byte[64_000]) { }

        public volatile bool IsClosed;

        public override long Position
        {
            get
            {
                Reading.Set();
                Release.Wait(10_000);
                return base.Position;
            }
            set => base.Position = value;
        }

        protected override void Dispose(bool disposing)
        {
            IsClosed = true;
            base.Dispose(disposing);
        }
    }

    private static short FrameValue(int frame) => (short)((frame + 1) * 1000);
}
