//-----------------------------------------------------------------------------
// Filename: AudioJitterBufferUnitTest.cs
//
// Description: Unit tests for the AudioJitterBuffer.
//
// History:
// 21 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Media.UnitTests;

[Trait("Category", "unit")]
public class AudioJitterBufferUnitTest
{
    private const uint Ssrc = 1234;
    private static readonly AudioFormat Pcma = new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA);

    private Microsoft.Extensions.Logging.ILogger logger = null;

    public AudioJitterBufferUnitTest(Xunit.Abstractions.ITestOutputHelper output)
    {
        logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
    }

    /// <summary>
    /// Packets in order come out as soon as they are added, one 20 ms piece each, with nothing held back.
    /// </summary>
    [Fact]
    public void PacketsInOrderComeOutAtOnceUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        for (int i = 0; i < 10; i++)
        {
            stream.Send(i, atMs: i * 20);
            Assert.Equal(new[] { (AudioFrameKind.Received, 160) }, stream.ReadAll(i * 20));
        }
        Assert.Equal(10, stream.Buffer.ReceivedPackets);
        Assert.Equal(0, stream.Buffer.ConcealedSamples);
    }

    /// <summary>
    /// A packet that comes after the one following it is waited for and put back in its place: the
    /// audio is what it would have been in order.
    /// </summary>
    [Fact]
    public void PacketOutOfOrderIsPutInItsPlaceUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var inOrder = new Stream(Pcma);
        for (int i = 0; i < 6; i++)
        {
            inOrder.Send(i, i * 20);
            inOrder.ReadAll(i * 20);
        }

        var swapped = new Stream(Pcma);
        foreach (var (packet, at) in new[] { (0, 0), (1, 20), (3, 60), (2, 65), (4, 80), (5, 100) })
        {
            swapped.Send(packet, at);
            swapped.ReadAll(at);
        }

        Assert.Equal(inOrder.Audio, swapped.Audio);
        Assert.Equal(0, swapped.Buffer.LostPackets);
        Assert.All(swapped.Kinds, k => Assert.Equal(AudioFrameKind.Received, k));
    }

    /// <summary>
    /// A packet that never comes is waited for 20 ms (no packet has come out of order yet), then
    /// its audio is made up, and the packets after it follow at once. Should it come after all, it
    /// is dropped.
    /// </summary>
    [Fact]
    public void LostPacketIsConcealedAfterTheWaitUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        stream.Send(0, 0);
        stream.Send(1, 20);
        stream.Send(3, 60);
        stream.Send(4, 61);
        Assert.Equal(new[] { (AudioFrameKind.Received, 160), (AudioFrameKind.Received, 160) }, stream.ReadAll(61));
        Assert.Empty(stream.ReadAll(79));
        Assert.Equal(new[] { (AudioFrameKind.Concealed, 160), (AudioFrameKind.Received, 160), (AudioFrameKind.Received, 160) },
            stream.ReadAll(81));
        Assert.Equal(1, stream.Buffer.LostPackets);

        stream.Send(2, 90);
        Assert.Empty(stream.ReadAll(90));
        Assert.Equal(1, stream.Buffer.LatePackets);
    }

    [Fact]
    public void DuplicatePacketIsDroppedUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        stream.Send(0, 0);
        stream.Send(2, 40);
        stream.Send(2, 41);
        stream.Send(1, 42);
        Assert.Equal(3, stream.ReadAll(42).Count);
        Assert.Equal(1, stream.Buffer.DuplicatePackets);
        stream.Send(1, 43);
        Assert.Empty(stream.ReadAll(43));
        Assert.Equal(1, stream.Buffer.LatePackets);
    }

    /// <summary>
    /// When packets stop coming, their time is filled as it passes, once the next is later than this
    /// stream's packets get: made up audio for 60 ms, then silence. Packets that come once their
    /// time is filled are kept, after the fill; one whose place went to the packets after it is dropped.
    /// </summary>
    [Fact]
    public void StallIsFilledAsTimePassesUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        for (int i = 0; i < 5; i++)
        {
            stream.Send(i, i * 20);
            stream.ReadAll(i * 20);
        }

        // Packet 5 is due at 100 ms; with no delays seen yet it is waited for 60 ms.
        Assert.Empty(stream.ReadAll(159));
        Assert.Equal(new[] { (AudioFrameKind.Concealed, 160) }, stream.ReadAll(161));
        Assert.Empty(stream.ReadAll(170));
        Assert.Equal(new[] { (AudioFrameKind.Concealed, 160), (AudioFrameKind.Concealed, 160) }, stream.ReadAll(201));
        // The concealer's audio ends 60 ms into the loss (10 ms full, 50 ms fading).
        Assert.Equal(new[] { (AudioFrameKind.Silence, 160) }, stream.ReadAll(221));

        stream.Send(5, 225);
        stream.Send(6, 226);
        stream.Send(7, 227);
        stream.Send(8, 228);
        stream.Send(9, 229);
        // Their time was filled, yet they come out after the fill rather than being lost: a reader without a
        // clock gets every word, late.
        Assert.Equal(Enumerable.Repeat((AudioFrameKind.Received, 160), 5), stream.ReadAll(229));
        Assert.Equal(0, stream.Buffer.LatePackets);

        // A packet whose place has been given to the ones after it is still dropped.
        stream.Send(11, 260);
        Assert.Empty(stream.ReadAll(270));
        Assert.Equal(new[] { (AudioFrameKind.Concealed, 160), (AudioFrameKind.Received, 160) }, stream.ReadAll(301));
        stream.Send(10, 302);
        Assert.Empty(stream.ReadAll(302));
        Assert.Equal(1, stream.Buffer.LatePackets);
    }

    /// <summary>
    /// A gap in the timestamps with no packet missing is a pause of the sender's: it comes out as silence.
    /// </summary>
    [Fact]
    public void PauseOfTheSenderIsSilenceUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        stream.Send(0, 0);
        stream.Send(1, 20);
        stream.Send(2, 120, timestampMs: 120);
        Assert.Equal(new[] { (AudioFrameKind.Received, 160), (AudioFrameKind.Received, 160), (AudioFrameKind.Silence, 640), (AudioFrameKind.Received, 160) },
            stream.ReadAll(120));
        Assert.Equal(0, stream.Buffer.LostPackets);
    }

    [Fact]
    public void SequenceNumbersWrapUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma, firstSeq: 65530, firstTs: uint.MaxValue - 500);
        for (int i = 0; i < 12; i++)
        {
            stream.Send(i, i * 20);
        }
        Assert.Equal(12, stream.ReadAll(240).Count(f => f.Item1 == AudioFrameKind.Received));
        Assert.Equal(0, stream.Buffer.LostPackets);
    }

    /// <summary>
    /// A new SSRC starts the stream again at once; a jump in sequence numbers only when the next
    /// packet follows on from it.
    /// </summary>
    [Fact]
    public void SenderStartingAgainIsFollowedUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        stream.Send(0, 0);
        stream.Send(1, 20);
        stream.Buffer.Add(Ssrc + 1, 999, 12345, Pcma.FormatID, stream.Payload(2), Ticks(40));
        Assert.Equal(3, stream.ReadAll(40).Count(f => f.Item1 == AudioFrameKind.Received));
        Assert.Equal(1, stream.Buffer.Restarts);

        stream.Buffer.Add(Ssrc + 1, 30000, 99999, Pcma.FormatID, stream.Payload(3), Ticks(60));
        Assert.Equal(1, stream.Buffer.DiscardedPackets);
        stream.Buffer.Add(Ssrc + 1, 30001, 100159, Pcma.FormatID, stream.Payload(4), Ticks(80));
        Assert.Equal(new[] { (AudioFrameKind.Received, 160) }, stream.ReadAll(80));
        Assert.Equal(2, stream.Buffer.Restarts);
    }

    /// <summary>
    /// G.729 makes up a lost packet with its own concealment, which carries on the voice.
    /// </summary>
    [Fact]
    public void G729UsesItsOwnConcealmentUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(new AudioFormat(SDPWellKnownMediaFormatsEnum.G729));
        for (int i = 0; i < 8; i++)
        {
            stream.Send(i, i * 20);
            stream.ReadAll(i * 20);
        }
        stream.Send(9, 180);
        var frames = stream.ReadAll(201);
        Assert.Equal(new[] { (AudioFrameKind.Concealed, 160), (AudioFrameKind.Received, 160) }, frames);
        var concealed = stream.Audio.Skip(8 * 160).Take(160);
        Assert.True(concealed.Max(s => Math.Abs((int)s)) > 1000, "The concealment is close to silent.");
    }

    private static long Ticks(double milliseconds) => (long)(milliseconds * Stopwatch.Frequency / 1000);

    /// <summary>
    /// For OPUS with in-band FEC, a lost packet is recovered from the packet after it, rather than made up.
    /// </summary>
    [Fact]
    public void OpusLossIsRecoveredFromInBandFecUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var opus = AudioCommonlyUsedFormats.OpusWebRTC;
        var packets = AudioEncoderUnitTest.EncodeWithInBandFec(11);
        var buffer = new AudioJitterBuffer(opus);
        var output = new short[5760];
        var frames = new List<(AudioFrameKind, int)>();
        void ReadAll(double atMs)
        {
            int count;
            while ((count = buffer.Read(Ticks(atMs), output, out var kind)) > 0)
            {
                frames.Add((kind, count));
            }
        }

        foreach (int i in Enumerable.Range(0, 11).Where(i => i != 8))
        {
            buffer.Add(Ssrc, (ushort)(100 + i), (uint)(5000 + i * 960), opus.FormatID, packets[i], Ticks(i * 20));
            ReadAll(i * 20);
        }
        ReadAll(201);

        Assert.Equal(Enumerable.Repeat((AudioFrameKind.Received, 960), 8)
            .Append((AudioFrameKind.Recovered, 960))
            .Concat(Enumerable.Repeat((AudioFrameKind.Received, 960), 2)), frames);
        Assert.Equal(1, buffer.LostPackets);
        Assert.Equal(1, buffer.RecoveredPackets);
        Assert.Equal(0, buffer.ConcealedSamples);
    }

    /// <summary>
    /// A malformed OPUS packet just after a lost one doesn't stall the stream: the gap is filled, the bad packet is
    /// read once in its own turn, and the packets after it are read as before. Whether the bad packet throws, and
    /// whether its FEC decodes, depends on the decoder: Concentus's own, or a system libopus that it finds.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x03 })]       // frame count code 3 with no count byte: the packet doesn't parse
    [InlineData(new byte[] { 0x48, 0xD1 })] // a one byte SILK frame with the LBRR bit set: the FEC doesn't decode
    public void MalformedOpusPacketAfterALossDoesNotStallUnitTest(byte[] malformed)
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var opus = AudioCommonlyUsedFormats.OpusWebRTC;
        var packets = AudioEncoderUnitTest.EncodeWithInBandFec(14);
        packets[9] = malformed;
        var buffer = new AudioJitterBuffer(opus);
        var output = new short[5760];
        var kinds = new List<AudioFrameKind>();
        int exceptions = 0;
        void ReadAll(double atMs)
        {
            while (exceptions < 10)
            {
                int count;
                try
                {
                    count = buffer.Read(Ticks(atMs), output, out var kind);
                    if (count > 0)
                    {
                        kinds.Add(kind);
                    }
                }
                catch (Exception)
                {
                    exceptions++;
                    continue;
                }
                if (count == 0)
                {
                    return;
                }
            }
        }

        foreach (int i in Enumerable.Range(0, 14).Where(i => i != 8))
        {
            buffer.Add(Ssrc, (ushort)(100 + i), (uint)(5000 + i * 960), opus.FormatID, packets[i], Ticks(i * 20));
            ReadAll(i * 20);
        }
        ReadAll(261);

        // Each of the 13 packets that came is read once: decoded, or thrown for.
        Assert.InRange(exceptions, 0, 1);
        Assert.Equal(13, kinds.Count(kind => kind == AudioFrameKind.Received) + exceptions);
        Assert.True(kinds.Contains(AudioFrameKind.Concealed) || buffer.RecoveredPackets == 1, "The gap was not filled.");
        Assert.Equal(1, buffer.LostPackets);
    }

    /// <summary>
    /// A timestamp far ahead on the next packet is the sender's timestamps jumping, not an hour's pause: the
    /// silence given out is no longer than the time that passed, and packets from before the jump keep their place.
    /// </summary>
    [Fact]
    public void TimestampJumpIsNoLongerThanTheTimePassedUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        const uint hour = 8000 * 3600;
        var stream = new Stream(Pcma);
        stream.Buffer.Add(Ssrc, 100, 5000, Pcma.FormatID, stream.Payload(0), Ticks(0));
        stream.Buffer.Add(Ssrc, 101, 5000 + 160 + hour, Pcma.FormatID, stream.Payload(1), Ticks(20));
        stream.Buffer.Add(Ssrc, 102, 5000 + 320 + hour, Pcma.FormatID, stream.Payload(2), Ticks(40));
        Assert.Equal(new[] { (AudioFrameKind.Received, 160), (AudioFrameKind.Silence, 160), (AudioFrameKind.Received, 160), (AudioFrameKind.Received, 160) },
            stream.ReadAll(40));

        // Out of order across the jump: the packet before it is on the timestamps as they were.
        var swapped = new Stream(Pcma);
        swapped.Buffer.Add(Ssrc, 100, 5000, Pcma.FormatID, swapped.Payload(0), Ticks(0));
        swapped.Buffer.Add(Ssrc, 102, 5000 + 320 + hour, Pcma.FormatID, swapped.Payload(2), Ticks(40));
        swapped.Buffer.Add(Ssrc, 101, 5000 + 160, Pcma.FormatID, swapped.Payload(1), Ticks(41));
        Assert.Equal(new[] { (AudioFrameKind.Received, 160), (AudioFrameKind.Received, 160), (AudioFrameKind.Silence, 320), (AudioFrameKind.Received, 160) },
            swapped.ReadAll(41));
        Assert.Equal(0, swapped.Buffer.LostPackets);
    }

    /// <summary>
    /// An out of order packet whose timestamp is far from those of the packets around it, ahead or behind, is
    /// put in its place by its sequence number: the gap in the timestamps is not given out as hours of silence.
    /// </summary>
    [Theory]
    [InlineData(5320u, 5320u + int.MaxValue, 0)]                 // Far ahead of the packet after it.
    [InlineData(5320u, unchecked(5320u - int.MaxValue), 0)]      // Far behind the packet before it.
    [InlineData(5320u + 28800000, 5160u + 28800000, 320)]        // The sender's timestamps jumped an hour at this packet.
    [InlineData(unchecked(5320u - 28800000), unchecked(5160u - 28800000), 0)] // And an hour back.
    public void OutOfOrderTimestampFarOffIsPutInItsPlaceUnitTest(uint nextTimestamp, uint timestamp, int silence)
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        // Once with the packet before it given out already, and once with it still held.
        foreach (bool readFirst in new[] { true, false })
        {
            var stream = new Stream(Pcma);
            stream.Buffer.Add(Ssrc, 100, 5000, Pcma.FormatID, stream.Payload(0), Ticks(0));
            if (readFirst)
            {
                Assert.Equal(new[] { (AudioFrameKind.Received, 160) }, stream.ReadAll(0));
            }
            stream.Buffer.Add(Ssrc, 102, nextTimestamp, Pcma.FormatID, stream.Payload(2), Ticks(40));
            stream.Buffer.Add(Ssrc, 101, timestamp, Pcma.FormatID, stream.Payload(1), Ticks(41));

            // No more reads than it can take, so that a failure doesn't read out days of silence.
            var output = new short[160];
            long silent = 0;
            for (int i = 0; i < 20; i++)
            {
                int count = stream.Buffer.Read(Ticks(41), output, out var kind);
                silent += kind == AudioFrameKind.Silence ? count : 0;
            }
            Assert.Equal(silence, silent);
            Assert.Equal(3, stream.Buffer.ReceivedPackets);
            Assert.Equal(0, stream.Buffer.LostPackets);
        }
    }

    /// <summary>
    /// After comfort noise the sender is quiet: when no packet comes, the time is filled with silence,
    /// not with voice made up from before the comfort noise.
    /// </summary>
    [Fact]
    public void ComfortNoiseIsFollowedBySilenceUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        for (int i = 0; i < 5; i++)
        {
            stream.Send(i, i * 20);
            stream.ReadAll(i * 20);
        }
        stream.Buffer.Add(Ssrc, 105, 5000 + 5 * 160, 13, new byte[] { 0x40 }, Ticks(100));
        Assert.Empty(stream.ReadAll(100));

        var filled = new[] { 161, 181, 201, 221 }.SelectMany(at => stream.ReadAll(at)).ToList();
        Assert.Equal(Enumerable.Repeat((AudioFrameKind.Silence, 160), 4), filled);
        Assert.Equal(0, stream.Buffer.ConcealedSamples);
        Assert.All(stream.Audio.Skip(5 * 160), s => Assert.Equal(0, s));
    }

    /// <summary>
    /// A G.729 Annex B SID frame, of the same payload type as the voice, is comfort noise too.
    /// </summary>
    [Fact]
    public void G729SidFrameIsComfortNoiseUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var g729 = new AudioFormat(SDPWellKnownMediaFormatsEnum.G729);
        var stream = new Stream(g729);
        for (int i = 0; i < 5; i++)
        {
            stream.Send(i, i * 20);
            stream.ReadAll(i * 20);
        }
        stream.Buffer.Add(Ssrc, 105, 5000 + 5 * 160, g729.FormatID, new byte[] { 0x12, 0x34 }, Ticks(100));
        Assert.Empty(stream.ReadAll(100));
        Assert.Equal(new[] { (AudioFrameKind.Silence, 160) }, stream.ReadAll(161));
        Assert.Equal(0, stream.Buffer.LatePackets);
        Assert.Equal(0, stream.Buffer.ConcealedSamples);
    }

    /// <summary>
    /// A late packet of the SSRC before a switch is dropped, rather than starting the stream again and
    /// putting old audio after new.
    /// </summary>
    [Fact]
    public void LatePacketOfThePreviousSsrcIsDroppedUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        stream.Send(0, 0);
        stream.Send(1, 20);
        stream.Buffer.Add(Ssrc + 1, 7000, 90000, Pcma.FormatID, stream.Payload(2), Ticks(40));
        stream.Send(2, 41);
        stream.Buffer.Add(Ssrc + 1, 7001, 90160, Pcma.FormatID, stream.Payload(3), Ticks(60));
        stream.Buffer.Add(Ssrc + 1, 7002, 90320, Pcma.FormatID, stream.Payload(4), Ticks(80));
        Assert.Equal(Enumerable.Repeat((AudioFrameKind.Received, 160), 5), stream.ReadAll(80));
        Assert.Equal(1, stream.Buffer.Restarts);
        Assert.Equal(1, stream.Buffer.DiscardedPackets);
    }

    /// <summary>
    /// A read without room for the packet throws and keeps it: the next read with room gives it out.
    /// </summary>
    [Fact]
    public void PacketIsKeptWhenTheOutputIsTooSmallUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma);
        stream.Send(0, 0);
        Assert.Throws<ArgumentException>(() => stream.Buffer.Read(Ticks(0), new short[80], out _));
        Assert.Equal(new[] { (AudioFrameKind.Received, 160) }, stream.ReadAll(0));
        Assert.Equal(1, stream.Buffer.ReceivedPackets);
    }

    /// <summary>
    /// A concealer given for a speech recogniser is used: its audio is silence once it has faded, and
    /// one at another rate than the stream's is refused.
    /// </summary>
    [Fact]
    public void GivenConcealerIsUsedUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var stream = new Stream(Pcma, concealer: new PcmLossConcealer(8000, 0, 30));
        for (int i = 0; i < 5; i++)
        {
            stream.Send(i, i * 20);
            stream.ReadAll(i * 20);
        }
        stream.Send(8, 160);
        int audible = 240;  // The concealer's 30 ms fade.
        Assert.Equal(new[] { (AudioFrameKind.Concealed, audible), (AudioFrameKind.Silence, 480 - audible), (AudioFrameKind.Received, 160) },
            stream.ReadAll(181));

        Assert.Throws<ArgumentException>(() => new AudioJitterBuffer(Pcma, concealer: new PcmLossConcealer(16000)));
    }

    /// <summary>A stream of 20 ms packets of a voiced sound, sent into a jitter buffer.</summary>
    private sealed class Stream
    {
        private readonly AudioFormat _format;
        private readonly AudioEncoder _encoder = new AudioEncoder();
        private readonly short[] _voice;
        private readonly int _firstSeq;
        private readonly uint _firstTs;
        private readonly short[] _output = new short[5760];

        public Stream(AudioFormat format, int firstSeq = 100, uint firstTs = 5000, PcmLossConcealer concealer = null)
        {
            _format = format;
            _firstSeq = firstSeq;
            _firstTs = firstTs;
            Buffer = new AudioJitterBuffer(format, concealer: concealer);
            _voice = new short[format.ClockRate * 2];
            for (int i = 0; i < _voice.Length; i++)
            {
                double t = (double)i / format.ClockRate;
                _voice[i] = (short)(5000 * (Math.Sin(2 * Math.PI * 180 * t) + 0.5 * Math.Sin(2 * Math.PI * 360 * t + 1)));
            }
        }

        public AudioJitterBuffer Buffer { get; }

        public List<short> Audio { get; } = new List<short>();

        public List<AudioFrameKind> Kinds { get; } = new List<AudioFrameKind>();

        public byte[] Payload(int packet)
        {
            int samples = _format.ClockRate / 50;
            return _encoder.EncodeAudio(_voice.Skip(packet * samples).Take(samples).ToArray(), _format);
        }

        public void Send(int packet, double atMs, double? timestampMs = null)
        {
            uint ts = _firstTs + (uint)((timestampMs ?? packet * 20) * _format.RtpClockRate / 1000);
            Buffer.Add(Ssrc, (ushort)(_firstSeq + packet), ts, _format.FormatID, Payload(packet), Ticks(atMs));
        }

        public List<(AudioFrameKind, int)> ReadAll(double atMs)
        {
            var frames = new List<(AudioFrameKind, int)>();
            int count;
            while ((count = Buffer.Read(Ticks(atMs), _output, out var kind)) > 0)
            {
                frames.Add((kind, count));
                Audio.AddRange(_output.Take(count));
                Kinds.Add(kind);
            }
            return frames;
        }
    }
}
