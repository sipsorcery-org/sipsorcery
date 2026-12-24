//-----------------------------------------------------------------------------
// Filename: AudioEncoderUnitTest.cs
//
// Description: Unit tests for the AudioEncoder class, in particular the OPUS
// encode path. The OPUS SDP format is always "opus/48000/2" (RFC 7587) but
// that channel count is a fixed wire-format declaration and does not describe
// the encoded stream, which is signalled in-band per packet. The library's
// PCM convention is mono, so the encoder must produce mono packets: a stereo
// configured encoder fed mono PCM consumes every two samples as one stereo
// frame, halving the duration and doubling the pitch of the audio.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 11 Jun 2026  Aaron Clauson   Created, Dublin, Ireland.
// 18 Dec 2026  Aaron Clauson   OPUS bandwidth kept within the far end's maxplaybackrate.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Concentus;
using Concentus.Enums;
using Concentus.Structs;
using Microsoft.Extensions.Logging;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Media.UnitTests
{
    [Trait("Category", "unit")]
    public class AudioEncoderUnitTest
    {
        private const int OPUS_CLOCK_RATE = 48000;
        private const int FRAME_DURATION_MILLISECONDS = 20;
        private const int SAMPLES_PER_FRAME = OPUS_CLOCK_RATE / 1000 * FRAME_DURATION_MILLISECONDS; // 960 mono samples.

        private Microsoft.Extensions.Logging.ILogger logger = null;

        public AudioEncoderUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static short[] CreateSineWavePcm(int sampleCount, int sampleRate, double frequencyHz)
        {
            var pcm = new short[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                pcm[i] = (short)(Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate) * short.MaxValue * 0.5);
            }
            return pcm;
        }

        /// <summary>
        /// Encodes 20ms of mono PCM and decodes it with an INDEPENDENT decoder, which is what a
        /// remote party (browser, SFU, SIP bridge) does. The decoded duration must match the
        /// input duration. A stereo configured encoder fed mono PCM produces a 10ms packet from
        /// 20ms of input, which a remote decoder plays back time-compressed and pitch-doubled;
        /// a round trip through the same matching mis-configured encoder/decoder pair masks the
        /// fault, which is why this test must NOT reuse the AudioEncoder for the decode.
        /// </summary>
        [Fact]
        public void OpusEncodePreservesDurationUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new AudioEncoder(includeOpus: true);
            var pcm = CreateSineWavePcm(SAMPLES_PER_FRAME, OPUS_CLOCK_RATE, 440);

            byte[] encoded = encoder.EncodeAudio(pcm, AudioCommonlyUsedFormats.OpusWebRTC);

            Assert.NotNull(encoded);
            Assert.True(encoded.Length > 0, "The OPUS encode produced an empty packet.");

            // Decode with a fresh, correctly configured mono decoder, equivalent to what the
            // remote party does.
            var independentDecoder = OpusCodecFactory.CreateDecoder(OPUS_CLOCK_RATE, 1);
            var decodedPcm = new float[SAMPLES_PER_FRAME * 2];
            int samplesPerChannel = independentDecoder.Decode(encoded, decodedPcm, decodedPcm.Length, false);

            Assert.Equal(SAMPLES_PER_FRAME, samplesPerChannel);
        }

        /// <summary>
        /// The decode path must honour the library's mono PCM convention: decoding a mono OPUS
        /// packet must return one sample per source sample, not stereo upmixed interleaved PCM
        /// which would double the apparent duration for downstream mono consumers (resampler,
        /// audio sinks).
        /// </summary>
        [Fact]
        public void OpusDecodeReturnsMonoPcmUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new AudioEncoder(includeOpus: true);
            var decoder = new AudioEncoder(includeOpus: true);
            var pcm = CreateSineWavePcm(SAMPLES_PER_FRAME, OPUS_CLOCK_RATE, 440);

            byte[] encoded = encoder.EncodeAudio(pcm, AudioCommonlyUsedFormats.OpusWebRTC);
            short[] decoded = decoder.DecodeAudio(encoded, AudioCommonlyUsedFormats.OpusWebRTC);

            Assert.Equal(SAMPLES_PER_FRAME, decoded.Length);
        }

        /// <summary>
        /// Sanity check that the encoded audio is a faithful rendition and not time-compressed:
        /// a 440Hz tone must come back with approximately the same number of zero crossings as
        /// went in. The stereo mis-configuration doubled the apparent frequency.
        /// </summary>
        [Fact]
        public void OpusRoundTripPreservesPitchUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new AudioEncoder(includeOpus: true);
            var pcm = CreateSineWavePcm(SAMPLES_PER_FRAME * 2, OPUS_CLOCK_RATE, 440);

            var independentDecoder = OpusCodecFactory.CreateDecoder(OPUS_CLOCK_RATE, 1);
            var decodedPcm = new float[SAMPLES_PER_FRAME * 2];
            int samplesPerChannel = 0;

            // The second frame is judged: the first opens with the codec's delay, near silence whose sign means nothing.
            for (int frame = 0; frame < 2; frame++)
            {
                byte[] encoded = encoder.EncodeAudio(pcm.AsSpan(frame * SAMPLES_PER_FRAME, SAMPLES_PER_FRAME).ToArray(), AudioCommonlyUsedFormats.OpusWebRTC);
                samplesPerChannel = independentDecoder.Decode(encoded, decodedPcm, decodedPcm.Length, false);
            }

            int ZeroCrossings(Func<int, float> sample, int count)
            {
                int crossings = 0;
                for (int i = 1; i < count; i++)
                {
                    if ((sample(i - 1) < 0 && sample(i) >= 0) || (sample(i - 1) >= 0 && sample(i) < 0))
                    {
                        crossings++;
                    }
                }
                return crossings;
            }

            int inputCrossings = ZeroCrossings(i => pcm[SAMPLES_PER_FRAME + i], SAMPLES_PER_FRAME);
            int outputCrossings = ZeroCrossings(i => decodedPcm[i], samplesPerChannel);

            logger.LogDebug("Zero crossings input {Input}, output {Output}.", inputCrossings, outputCrossings);

            // The codec start-up transient means the first frame is not bit-faithful, so allow a
            // generous tolerance. The mis-configuration error mode was a factor of 2.
            Assert.InRange(outputCrossings, inputCrossings / 2 + 1, inputCrossings * 3 / 2);
        }

        /// <summary>
        /// A remote peer is free to send genuinely stereo OPUS packets (the SDP is always
        /// "opus/48000/2" and the stream channel count is signalled in-band, RFC 7587). The
        /// decoder must downmix such packets to mono to honour the library's PCM convention,
        /// which the OPUS decoder API supports natively (RFC 6716 requires decoding any packet
        /// to the configured channel count). Pins the receive path against peers such as the
        /// OpenAI realtime endpoint.
        /// </summary>
        [Fact]
        public void OpusDecodeOfStereoStreamDownmixesToMonoUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // Build a genuine stereo packet with an independent stereo encoder.
            var stereoEncoder = OpusCodecFactory.CreateEncoder(OPUS_CLOCK_RATE, 2, Concentus.Enums.OpusApplication.OPUS_APPLICATION_VOIP);
            var monoPcm = CreateSineWavePcm(SAMPLES_PER_FRAME, OPUS_CLOCK_RATE, 440);
            var stereoPcm = new short[SAMPLES_PER_FRAME * 2];
            for (int i = 0; i < SAMPLES_PER_FRAME; i++)
            {
                stereoPcm[i * 2] = monoPcm[i];
                stereoPcm[i * 2 + 1] = monoPcm[i];
            }

            var packet = new byte[1275];
            int encodedLength = stereoEncoder.Encode(stereoPcm, SAMPLES_PER_FRAME, packet, packet.Length);
            Assert.True(encodedLength > 0, "The stereo OPUS encode produced an empty packet.");

            var decoder = new AudioEncoder(includeOpus: true);
            short[] decoded = decoder.DecodeAudio(packet.AsSpan(0, encodedLength).ToArray(), AudioCommonlyUsedFormats.OpusWebRTC);

            // The stereo packet must come back as 20ms of MONO PCM.
            Assert.Equal(SAMPLES_PER_FRAME, decoded.Length);
        }

        /// <summary>
        /// One second of a signal with energy right up the spectrum, 20 ms at a time: a 150 Hz
        /// voice-like buzz with harmonics to 20 kHz, its level rising and falling, plus a little
        /// noise. Enough for the encoder to pick its widest mode, as it does for speech.
        /// </summary>
        private static List<short[]> CreateWideSignalFrames(int frameCount)
        {
            var random = new Random(1);
            var frames = new List<short[]>();
            for (int f = 0; f < frameCount; f++)
            {
                var pcm = new short[SAMPLES_PER_FRAME];
                for (int i = 0; i < SAMPLES_PER_FRAME; i++)
                {
                    int n = f * SAMPLES_PER_FRAME + i;
                    double t = (double)n / OPUS_CLOCK_RATE;
                    double sample = 0;
                    for (int h = 1; h * 150 < 20000; h++)
                    {
                        sample += Math.Sin(2.0 * Math.PI * 150 * h * t) / h;
                    }
                    double level = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 3 * t);
                    pcm[i] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, (sample * 0.15 * level + (random.NextDouble() - 0.5) * 0.02) * short.MaxValue));
                }
                frames.Add(pcm);
            }
            return frames;
        }

        /// <summary>The audio bandwidth of an OPUS packet, in Hz, from its TOC byte (RFC 6716 section 3.1).</summary>
        private static int GetPacketBandwidthHz(byte[] packet)
        {
            int config = packet[0] >> 3;
            if (config < 12)
            {
                return new[] { 4000, 6000, 8000 }[config / 4];   // SILK: NB, MB, WB.
            }
            if (config < 16)
            {
                return config < 14 ? 12000 : 20000;              // Hybrid: SWB, FB.
            }
            return new[] { 4000, 8000, 12000, 20000 }[(config - 16) / 4];   // CELT: NB, WB, SWB, FB.
        }

        /// <summary>
        /// The far end's maxplaybackrate (RFC 7587 section 6.1) is the highest rate it renders at:
        /// what's encoded for it must stay within half of it.
        /// </summary>
        [Theory]
        [InlineData(8000)]
        [InlineData(12000)]
        [InlineData(16000)]
        [InlineData(24000)]
        public void OpusEncodeKeepsWithinMaxPlaybackRateUnitTest(int maxPlaybackRate)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var format = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, $"minptime=10;useinbandfec=1;maxplaybackrate={maxPlaybackRate}");
            var encoder = new AudioEncoder(includeOpus: true);

            var packets = CreateWideSignalFrames(50).Select(frame => encoder.EncodeAudio(frame, format)).ToList();

            Assert.All(packets, packet => Assert.InRange(GetPacketBandwidthHz(packet), 1, maxPlaybackRate / 2));
        }

        /// <summary>
        /// The same for each encoder Concentus can give: its own, and the system's libopus where there is one. With
        /// this signal libopus goes to CELT-only after a few frames, and CELT has no mediumband.
        /// </summary>
        [Theory]
        [InlineData(8000)]
        [InlineData(12000)]
        [InlineData(16000)]
        [InlineData(24000)]
        public void OpusManagedEncoderKeepsWithinMaxPlaybackRateUnitTest(int maxPlaybackRate) =>
            AssertOpusEncoderKeepsWithin(false, maxPlaybackRate);

        /// <inheritdoc cref="OpusManagedEncoderKeepsWithinMaxPlaybackRateUnitTest"/>
        [NativeOpusTheory]
        [InlineData(8000)]
        [InlineData(12000)]
        [InlineData(16000)]
        [InlineData(24000)]
        public void OpusNativeEncoderKeepsWithinMaxPlaybackRateUnitTest(int maxPlaybackRate) =>
            AssertOpusEncoderKeepsWithin(true, maxPlaybackRate);

        /// <summary>
        /// The far end's fmtp can change during a call. Once it no longer asks for mediumband, the encoder picks its
        /// mode itself again and goes wider than SILK's mediumband.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OpusEncoderWidensAgainAfterMediumbandUnitTest(bool isNative)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var encoder = CreateOpusEncoder(isNative);
            if (encoder == null)
            {
                return; // no libopus here, the managed case covers the rest
            }

            AudioEncoder.SetOpusMaxBandwidth(encoder, "maxplaybackrate=12000");
            Assert.All(Encode(encoder, CreateWideSignalFrames(25)), packet => Assert.InRange(GetPacketBandwidthHz(packet), 1, 6000));

            AudioEncoder.SetOpusMaxBandwidth(encoder, "useinbandfec=1");
            Assert.Contains(Encode(encoder, CreateWideSignalFrames(50)), packet => GetPacketBandwidthHz(packet) > 8000);
        }

        private void AssertOpusEncoderKeepsWithin(bool isNative, int maxPlaybackRate)
        {
            logger.LogDebug("--> {MethodName} {Native} {MaxPlaybackRate}", TestHelper.GetCurrentMethodName(), isNative, maxPlaybackRate);

            using var encoder = CreateOpusEncoder(isNative);
            Assert.NotNull(encoder);
            AudioEncoder.SetOpusMaxBandwidth(encoder, $"minptime=10;useinbandfec=1;maxplaybackrate={maxPlaybackRate}");

            Assert.All(Encode(encoder, CreateWideSignalFrames(50)), packet => Assert.InRange(GetPacketBandwidthHz(packet), 1, maxPlaybackRate / 2));
        }

        private static List<byte[]> Encode(IOpusEncoder encoder, List<short[]> frames)
        {
            var packet = new byte[1275];
            return frames.Select(frame => packet.AsSpan(0, encoder.Encode(frame, frame.Length, packet, packet.Length)).ToArray()).ToList();
        }

        private static readonly object _opusFactoryLock = new object();

        /// <summary>
        /// A mono encoder from Concentus's own code, or from the system's libopus; null if there is none. The choice
        /// is a global setting of the factory, so it's restored at once.
        /// </summary>
        private static IOpusEncoder CreateOpusEncoder(bool isNative)
        {
            lock (_opusFactoryLock)
            {
                bool attemptNative = OpusCodecFactory.AttemptToUseNativeLibrary;
                OpusCodecFactory.AttemptToUseNativeLibrary = isNative;
                try
                {
                    var encoder = OpusCodecFactory.CreateEncoder(OPUS_CLOCK_RATE, 1, OpusApplication.OPUS_APPLICATION_VOIP);
                    if (isNative && encoder is Concentus.Structs.OpusEncoder)
                    {
                        encoder.Dispose();
                        return null;
                    }
                    return encoder;
                }
                finally
                {
                    OpusCodecFactory.AttemptToUseNativeLibrary = attemptNative;
                }
            }
        }

        /// <summary>A theory on the system's libopus, skipped where Concentus finds none.</summary>
        internal sealed class NativeOpusTheoryAttribute : TheoryAttribute
        {
            public NativeOpusTheoryAttribute()
            {
                using var encoder = CreateOpusEncoder(true);
                if (encoder == null)
                {
                    Skip = "Concentus finds no libopus on this machine.";
                }
            }
        }

        /// <summary>
        /// The softphone's iPhone app asks for maxplaybackrate=16000 and decodes OPUS at 16 kHz
        /// with Concentus. Encoded for its fmtp, the audio must come through a 16 kHz decoder.
        /// (Concentus up to 2.2.2 decoded hybrid packets, what speech gets at fullband, to silence
        /// at that rate, so this failed before the encoder kept within maxplaybackrate; with 2.2.3
        /// the decoder copes either way, and the bandwidth tests above are what pin the encoder.)
        /// </summary>
        [Fact]
        public void OpusEncodeForMaxPlaybackRate16kDecodesAt16kUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var phoneFormat = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, "minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000");
            var encoder = new AudioEncoder(includeOpus: true);
            var frames = CreateWideSignalFrames(50);
            double inputRms = Math.Sqrt(frames.SelectMany(f => f).Average(x => (double)x * x));

            var decoder = OpusCodecFactory.CreateDecoder(16000, 1);
            var decoded = new List<short>();
            var buffer = new short[16000 * 120 / 1000];
            foreach (var frame in frames)
            {
                int samples = decoder.Decode(encoder.EncodeAudio(frame, phoneFormat), buffer, buffer.Length, false);
                decoded.AddRange(buffer.Take(samples));
            }
            // The first frames are the codec starting up.
            double outputRms = Math.Sqrt(decoded.Skip(16000 / 5).Average(x => (double)x * x));

            logger.LogDebug("Input RMS {Input:0}, decoded at 16 kHz RMS {Output:0}.", inputRms, outputRms);
            Assert.Equal(50 * 320, decoded.Count);
            // Most of the signal's energy is below 8 kHz: a good part of it must come through.
            Assert.True(outputRms > inputRms / 4, $"Decoded at 16 kHz the audio was {outputRms:0} RMS against {inputRms:0} in.");
        }

        [Theory]
        [InlineData(null, OpusBandwidth.OPUS_BANDWIDTH_FULLBAND)]
        [InlineData("", OpusBandwidth.OPUS_BANDWIDTH_FULLBAND)]
        [InlineData("useinbandfec=1", OpusBandwidth.OPUS_BANDWIDTH_FULLBAND)]
        [InlineData("maxplaybackrate=48000", OpusBandwidth.OPUS_BANDWIDTH_FULLBAND)]
        [InlineData("minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000", OpusBandwidth.OPUS_BANDWIDTH_WIDEBAND)]
        [InlineData(" MaxPlaybackRate = 8000 ", OpusBandwidth.OPUS_BANDWIDTH_NARROWBAND)]
        [InlineData("maxplaybackrate=12000", OpusBandwidth.OPUS_BANDWIDTH_MEDIUMBAND)]
        [InlineData("maxplaybackrate=24000", OpusBandwidth.OPUS_BANDWIDTH_SUPERWIDEBAND)]
        [InlineData("maxplaybackrate=nonsense", OpusBandwidth.OPUS_BANDWIDTH_FULLBAND)]
        [InlineData("maxplaybackrate=0", OpusBandwidth.OPUS_BANDWIDTH_FULLBAND)]
        public void OpusMaxBandwidthFromFmtpUnitTest(string fmtp, OpusBandwidth expected)
        {
            Assert.Equal(expected, AudioEncoder.GetOpusMaxBandwidth(fmtp));
        }

        /// <summary>
        /// A new remote description that brings maxplaybackrate down to 16 kHz applies from the
        /// next packet: out of the hybrid modes at once. (Further down, from wideband to
        /// narrowband, SILK changes over a few seconds, as libopus does.)
        /// </summary>
        [Fact]
        public void OpusEncodeFollowsChangedMaxPlaybackRateUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var fullband = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, "useinbandfec=1");
            var wideband = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, "useinbandfec=1;maxplaybackrate=16000");
            var encoder = new AudioEncoder(includeOpus: true);
            var frames = CreateWideSignalFrames(50);

            var before = frames.Take(25).Select(frame => encoder.EncodeAudio(frame, fullband)).ToList();
            var after = frames.Skip(25).Select(frame => encoder.EncodeAudio(frame, wideband)).ToList();

            Assert.Contains(before, packet => GetPacketBandwidthHz(packet) > 8000);
            Assert.All(after, packet => Assert.InRange(GetPacketBandwidthHz(packet), 1, 8000));
        }

        private const uint OUR_SSRC = 0x1234;
        private const uint OTHER_SSRC = 0x5678;

        /// <summary>A receiver report, or a sender report, of the loss (of 256) on the stream <paramref name="ssrc"/>.</summary>
        private static RTCPCompoundPacket CreateLossReport(uint ssrc, byte fractionLost, bool fromSender = false)
        {
            var samples = new List<ReceptionReportSample> { new ReceptionReportSample(ssrc, fractionLost, 0, 0, 0, 0, 0) };
            var sdes = new RTCPSDesReport(0x9999, "far end");
            return fromSender
                ? new RTCPCompoundPacket(new RTCPSenderReport(0x9999, 0, 0, 0, 0, samples), sdes)
                : new RTCPCompoundPacket(new RTCPReceiverReport(0x9999, samples), sdes);
        }

        /// <summary>
        /// Whether an OPUS packet of one 20 ms mono frame carries in-band FEC: the LBRR flag, the second bit of a SILK or
        /// hybrid frame (RFC 6716 section 4.2.3). CELT has none.
        /// </summary>
        private static bool HasFec(byte[] packet) => packet[0] >> 3 < 16 && (packet[1] & 0x40) != 0;

        /// <summary>The packets of <paramref name="frames"/> that carry in-band FEC.</summary>
        private static int CountFec(AudioEncoder encoder, List<short[]> frames, string fmtp)
        {
            var format = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, fmtp);
            return frames.Count(frame => HasFec(encoder.EncodeAudio(frame, format)));
        }

        /// <summary>
        /// The packets carry in-band FEC once the far end reports loss on our stream, in either kind of report, if its fmtp
        /// says it takes it.
        /// </summary>
        [Theory]
        [InlineData("useinbandfec=1", OUR_SSRC, 64, false, true)]
        [InlineData("maxplaybackrate=16000;useinbandfec=1", OUR_SSRC, 64, false, true)]
        [InlineData("maxplaybackrate=16000;useinbandfec=1", OUR_SSRC, 64, true, true)]
        [InlineData("maxplaybackrate=16000;useinbandfec=1", OUR_SSRC, 0, false, false)]
        [InlineData("maxplaybackrate=16000;useinbandfec=1", OTHER_SSRC, 64, false, false)]
        [InlineData("maxplaybackrate=16000;useinbandfec=0", OUR_SSRC, 64, false, false)]
        [InlineData("maxplaybackrate=16000", OUR_SSRC, 64, false, false)]
        public void OpusFecFollowsReportedLossUnitTest(string fmtp, uint ssrc, byte fractionLost, bool fromSender, bool expected)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new AudioEncoder(includeOpus: true);
            var frames = CreateWideSignalFrames(50);

            Assert.Equal(0, CountFec(encoder, frames, fmtp));

            encoder.OnReceiveReport(CreateLossReport(ssrc, fractionLost, fromSender), OUR_SSRC);
            int fec = CountFec(encoder, frames, fmtp);

            logger.LogDebug("{Fec} packets of {Count} carry FEC.", fec, frames.Count);
            Assert.Equal(expected, fec > frames.Count / 2);
            Assert.True(expected || fec == 0);
        }

        /// <summary>A packet that's lost is had back from the FEC in the next one, once the far end has reported loss.</summary>
        [Fact]
        public void OpusFecRecoversLostPacketUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var format = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, "maxplaybackrate=16000;useinbandfec=1");
            var encoder = new AudioEncoder(includeOpus: true);
            encoder.OnReceiveReport(CreateLossReport(OUR_SSRC, 64), OUR_SSRC);
            var packets = CreateWideSignalFrames(50).Select(frame => encoder.EncodeAudio(frame, format)).ToList();
            int lost = packets.FindLastIndex(HasFec) - 1;

            var whole = OpusCodecFactory.CreateDecoder(OPUS_CLOCK_RATE, 1);
            var recovering = OpusCodecFactory.CreateDecoder(OPUS_CLOCK_RATE, 1);
            var concealing = OpusCodecFactory.CreateDecoder(OPUS_CLOCK_RATE, 1);
            var expected = new short[SAMPLES_PER_FRAME];
            var recovered = new short[SAMPLES_PER_FRAME];
            var concealed = new short[SAMPLES_PER_FRAME];
            for (int i = 0; i < lost; i++)
            {
                whole.Decode(packets[i], expected, SAMPLES_PER_FRAME);
                recovering.Decode(packets[i], recovered, SAMPLES_PER_FRAME);
                concealing.Decode(packets[i], concealed, SAMPLES_PER_FRAME);
            }
            whole.Decode(packets[lost], expected, SAMPLES_PER_FRAME);
            recovering.Decode(packets[lost + 1], recovered, SAMPLES_PER_FRAME, true);
            concealing.Decode(ReadOnlySpan<byte>.Empty, concealed, SAMPLES_PER_FRAME);

            double Error(short[] pcm) => pcm.Zip(expected, (a, b) => Math.Pow(a - b, 2)).Sum();
            logger.LogDebug("Squared error: {Fec} from the FEC, {Concealed} concealed.", Error(recovered), Error(concealed));
            Assert.True(Error(recovered) < Error(concealed) / 2);
        }

        /// <summary>
        /// Until loss is reported the packets are the same, byte for byte, as for a far end that doesn't take FEC.
        /// </summary>
        [Fact]
        public void OpusFecCostsNothingWithoutLossUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var withFec = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, "useinbandfec=1");
            var withoutFec = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, null);
            var encoder = new AudioEncoder(includeOpus: true);
            var other = new AudioEncoder(includeOpus: true);
            encoder.OnReceiveReport(CreateLossReport(OUR_SSRC, 0), OUR_SSRC);

            Assert.All(CreateWideSignalFrames(50), frame =>
                Assert.Equal(other.EncodeAudio(frame, withoutFec), encoder.EncodeAudio(frame, withFec)));
        }

        /// <summary>
        /// The bitrate stays within the far end's maxaveragebitrate (RFC 7587 section 6.1), and is what it was once a new
        /// remote description has none. One that's above the encoder's own changes nothing.
        /// </summary>
        [Fact]
        public void OpusEncodeKeepsWithinMaxAverageBitrateUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var frames = CreateWideSignalFrames(100);
            int Bitrate(AudioEncoder encoder, string fmtp)
            {
                var format = new AudioFormat(111, "OPUS", OPUS_CLOCK_RATE, 2, fmtp);
                int bytes = frames.Sum(frame => encoder.EncodeAudio(frame, format).Length);
                return bytes * 8 * 1000 / (frames.Count * FRAME_DURATION_MILLISECONDS);
            }

            var encoder = new AudioEncoder(includeOpus: true);
            int own = Bitrate(encoder, "useinbandfec=1");
            int capped = Bitrate(encoder, "useinbandfec=1;maxaveragebitrate=20000");
            int lower = Bitrate(encoder, "useinbandfec=1;maxaveragebitrate=12000");
            int restored = Bitrate(encoder, "useinbandfec=1");
            int above = Bitrate(new AudioEncoder(includeOpus: true), "useinbandfec=1;maxaveragebitrate=510000");

            logger.LogDebug("{Own}, {Capped}, {Lower}, {Restored}, {Above} bit/s.", own, capped, lower, restored, above);
            Assert.True(own > 40000);
            Assert.InRange(capped, 15000, 23000);
            Assert.InRange(lower, 8000, 15000);
            Assert.InRange(restored, own * 9 / 10, own * 11 / 10);
            Assert.Equal(own, above);
        }

        /// <summary>
        /// L16 is big endian on the wire, PCM_S16LE little endian. Half a sample at the end is left out.
        /// </summary>
        [Fact]
        public void LinearSamplesAreInTheByteOrderOfTheirFormatUnitTest()
        {
            var bigEndian = new AudioFormat(AudioCodecsEnum.L16, 117, 16000);
            var littleEndian = new AudioFormat(AudioCodecsEnum.PCM_S16LE, 118, 16000);
            var encoder = new AudioEncoder();
            short[] pcm = { 0x0102, -2, short.MinValue };

            Assert.Equal(new byte[] { 0x01, 0x02, 0xff, 0xfe, 0x80, 0x00 }, encoder.EncodeAudio(pcm, bigEndian));
            Assert.Equal(new byte[] { 0x02, 0x01, 0xfe, 0xff, 0x00, 0x80 }, encoder.EncodeAudio(pcm, littleEndian));
            Assert.Equal(pcm, encoder.DecodeAudio(encoder.EncodeAudio(pcm, bigEndian), bigEndian));
            Assert.Equal(pcm, encoder.DecodeAudio(encoder.EncodeAudio(pcm, littleEndian), littleEndian));
            Assert.Equal(pcm.Take(2), encoder.DecodeAudio(encoder.EncodeAudio(pcm, bigEndian).Take(5).ToArray(), bigEndian));
        }

        /// <summary>
        /// Five G.729 frames of a voiced sound with the fourth lost. The expected samples are what the
        /// ITU-T reference decoder (G.729 Annex C) makes up for it from the frames before.
        /// </summary>
        [Fact]
        public void G729ConcealsLikeTheReferenceDecoderUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var packets = SIPSorcery.Sys.TypeExtensions.ParseHexStr(
                "23BF8E4000FACB6DC27D" +
                "703B49EB96359DA3532C" +
                "60BE8CF20C55AF7001E9" +
                "7833D959B6B9313B4EA1" +
                "60F78BC0510D70D6C42F");
            var expected = new short[]
            {
                -3718, -1998, -541, 449, -40, -14, -117, 1703, 2582, 1782, 5200, 4471, 1950, 1780, -8029, -9016,
                -4723, -3172, -723, 637, 1147, 715, 756, 1146, 2411, 3491, 2966, 1962, 2824, 2190, 4908, 2916,
                -6655, -5398, -4130, -3646, -1721, -592, 495, 52, -227, 159, 1021, 2124, 2387, 1575, 3921, 2993,
                1304, 998, -6047, -7113, -3683, -2664, -683, 477, 898, 779, 736, 1129, 1906, 2820, 2259, 1577,
                2180, 1620, 3813, 2018, -5022, -4376, -3099, -2932, -1288, -462, 359, 102, -276, 240, 1060, 1879,
            };

            var encoder = new AudioEncoder();
            var format = new AudioFormat(SDPWellKnownMediaFormatsEnum.G729);
            for (int frame = 0; frame < 3; frame++)
            {
                Assert.Equal(80, encoder.DecodeAudio(packets.Skip(frame * 10).Take(10).ToArray(), format).Length);
            }
            var concealed = new short[80];
            Assert.True(encoder.TryConcealAudio(format, concealed));
            Assert.Equal(80, encoder.DecodeAudio(packets.Skip(40).Take(10).ToArray(), format).Length);

            for (int i = 0; i < expected.Length; i++)
            {
                // One step of tolerance, as the last bits of a float may change with the platform.
                Assert.InRange(concealed[i], expected[i] - 1, expected[i] + 1);
            }
            Assert.Throws<ArgumentException>(() => encoder.TryConcealAudio(format, new short[100]));
        }

        /// <summary>
        /// A lost OPUS packet of a steady tone is made up by the decoder's concealment, which
        /// carries the tone on rather than leaving silence, and the packets after it still decode.
        /// </summary>
        [Fact]
        public void OpusConcealsALostPacketUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var sender = new AudioEncoder(includeOpus: true);
            var receiver = new AudioEncoder(includeOpus: true);
            var format = AudioCommonlyUsedFormats.OpusWebRTC;
            var tone = CreateSineWavePcm(SAMPLES_PER_FRAME * 12, OPUS_CLOCK_RATE, 300);
            var packets = Enumerable.Range(0, 12)
                .Select(i => sender.EncodeAudio(tone.Skip(i * SAMPLES_PER_FRAME).Take(SAMPLES_PER_FRAME).ToArray(), format))
                .ToList();

            for (int i = 0; i < 8; i++)
            {
                receiver.DecodeAudio(packets[i], format);
            }
            var concealed = new short[SAMPLES_PER_FRAME];
            Assert.True(receiver.TryConcealAudio(format, concealed));
            var after = receiver.DecodeAudio(packets[9], format);

            double Rms(IEnumerable<short> samples) => Math.Sqrt(samples.Select(s => (double)s * s).Average());
            double level = Rms(tone);
            logger.LogDebug("Tone {Level:F0}, concealed {Concealed:F0}, next packet {After:F0}.", level, Rms(concealed), Rms(after));
            Assert.True(Rms(concealed.Take(SAMPLES_PER_FRAME / 2)) > level * 0.5, "The concealment is close to silent.");
            Assert.Equal(SAMPLES_PER_FRAME, after.Length);
            Assert.True(Rms(after) > level * 0.5);
            Assert.Throws<ArgumentException>(() => receiver.TryConcealAudio(format, new short[100]));
        }

        /// <summary>
        /// The codecs without a concealment of their own say so, and leave the output alone.
        /// </summary>
        [Theory]
        [InlineData(SDPWellKnownMediaFormatsEnum.PCMU)]
        [InlineData(SDPWellKnownMediaFormatsEnum.PCMA)]
        [InlineData(SDPWellKnownMediaFormatsEnum.G722)]
        public void ConcealIsFalseWithoutACodecConcealmentUnitTest(SDPWellKnownMediaFormatsEnum codec)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var output = Enumerable.Repeat((short)7, 160).ToArray();
            Assert.False(new AudioEncoder().TryConcealAudio(new AudioFormat(codec), output));
            Assert.All(output, s => Assert.Equal(7, s));
        }

        private static AudioFormat FormatOf(AudioCodecsEnum codec) => codec switch
        {
            AudioCodecsEnum.OPUS => AudioCommonlyUsedFormats.OpusWebRTC,
            AudioCodecsEnum.L16 => new AudioFormat(AudioCodecsEnum.L16, 118, 8000),
            _ => new AudioFormat((SDPWellKnownMediaFormatsEnum)Enum.Parse(typeof(SDPWellKnownMediaFormatsEnum), codec.ToString())),
        };

        private static List<byte[]> EncodeTone(AudioFormat format, int packets, int milliseconds = 20)
        {
            var sender = new AudioEncoder(includeLinearFormats: true, includeOpus: true);
            int samples = format.ClockRate * milliseconds / 1000;
            var tone = CreateSineWavePcm(samples * packets, format.ClockRate, 300);
            return Enumerable.Range(0, packets)
                .Select(i => sender.EncodeAudio(tone.Skip(i * samples).Take(samples).ToArray(), format))
                .ToList();
        }

        /// <summary>
        /// A packet decoded into a buffer of the caller's comes out as <c>DecodeAudio</c> gives it in an array,
        /// for every codec, with nothing allocated once the decoder is made. OPUS's decoder (Concentus) allocates
        /// within each decode, so for OPUS only the array is saved.
        /// </summary>
        [Theory]
        [InlineData(AudioCodecsEnum.PCMU)]
        [InlineData(AudioCodecsEnum.PCMA)]
        [InlineData(AudioCodecsEnum.G722)]
        [InlineData(AudioCodecsEnum.G729)]
        [InlineData(AudioCodecsEnum.L16)]
        [InlineData(AudioCodecsEnum.OPUS)]
        public void DecodeIntoABufferUnitTest(AudioCodecsEnum codec)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var format = FormatOf(codec);
            var packets = EncodeTone(format, 10);
            var byArray = new AudioEncoder(includeLinearFormats: true, includeOpus: true);
            var bySpan = new AudioEncoder(includeLinearFormats: true, includeOpus: true);
            var output = new short[format.ClockRate * 120 / 1000];

            for (int i = 0; i < packets.Count; i++)
            {
                var expected = byArray.DecodeAudio(packets[i], format);
#if NET
                long before = GC.GetAllocatedBytesForCurrentThread();
#endif
                int count = bySpan.DecodeAudio(packets[i], format, output);
#if NET
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                if (i > 0 && codec != AudioCodecsEnum.OPUS)
                {
                    Assert.Equal(0, allocated);
                }
#endif
                Assert.Equal(format.ClockRate / 50, count);
                Assert.Equal(expected, output.Take(count));
            }
        }

        /// <summary>
        /// A buffer without room for the packet is turned down before anything is decoded: the decoder's
        /// state is as it was, so the packet decodes as it would have.
        /// </summary>
        [Theory]
        [InlineData(AudioCodecsEnum.G722)]
        [InlineData(AudioCodecsEnum.G729)]
        [InlineData(AudioCodecsEnum.OPUS)]
        public void DecodeWithoutRoomLeavesTheDecoderAloneUnitTest(AudioCodecsEnum codec)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var format = FormatOf(codec);
            var packets = EncodeTone(format, 3);
            var straight = new AudioEncoder(includeOpus: true);
            var turnedDown = new AudioEncoder(includeOpus: true);
            var output = new short[format.ClockRate * 120 / 1000];

            turnedDown.DecodeAudio(packets[0], format, output);
            Assert.Throws<ArgumentException>(() => turnedDown.DecodeAudio(packets[1], format, new short[10]));
            straight.DecodeAudio(packets[0], format);
            for (int i = 1; i < packets.Count; i++)
            {
                int count = turnedDown.DecodeAudio(packets[i], format, output);
                Assert.Equal(straight.DecodeAudio(packets[i], format), output.Take(count));
            }
        }

        /// <summary>
        /// An OPUS packet of 120 ms, the longest there is, decodes whole; an empty one decodes to nothing.
        /// </summary>
        [Fact]
        public void OpusDecodesLongPacketsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var format = AudioCommonlyUsedFormats.OpusWebRTC;
            var halves = EncodeTone(format, 2, milliseconds: 60);
            var repacketizer = new OpusRepacketizer();
            foreach (var half in halves)
            {
                Assert.Equal(0, repacketizer.AddPacket(half, 0, half.Length));
            }
            var joined = new byte[halves.Sum(h => h.Length) + 16];
            var packet = joined.AsSpan(0, repacketizer.CreatePacket(joined, 0, joined.Length)).ToArray();

            Assert.Equal(OPUS_CLOCK_RATE * 120 / 1000, new AudioEncoder(includeOpus: true).DecodeAudio(packet, format).Length);
            Assert.Empty(new AudioEncoder(includeOpus: true).DecodeAudio(Array.Empty<byte>(), format));
        }

        /// <summary>
        /// 20 ms OPUS packets of a voiced sound from a sender that adds in-band FEC, as one told of loss does.
        /// </summary>
        internal static List<byte[]> EncodeWithInBandFec(int packets)
        {
            var encoder = OpusCodecFactory.CreateEncoder(OPUS_CLOCK_RATE, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            encoder.UseInbandFEC = true;
            encoder.PacketLossPercent = 20;
            encoder.Bitrate = 24000;
            encoder.Bandwidth = OpusBandwidth.OPUS_BANDWIDTH_WIDEBAND;
            encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;

            var voice = new short[SAMPLES_PER_FRAME * packets];
            for (int i = 0; i < voice.Length; i++)
            {
                double t = (double)i / OPUS_CLOCK_RATE;
                double syllable = 0.6 + 0.4 * Math.Sin(2 * Math.PI * 3 * t);
                voice[i] = (short)(6000 * syllable * (Math.Sin(2 * Math.PI * 150 * t) + 0.5 * Math.Sin(2 * Math.PI * 300 * t + 1) + 0.25 * Math.Sin(2 * Math.PI * 450 * t + 2)));
            }

            var packet = new byte[1275];
            return Enumerable.Range(0, packets)
                .Select(i => packet.AsSpan(0, encoder.Encode(voice.AsSpan(i * SAMPLES_PER_FRAME, SAMPLES_PER_FRAME), SAMPLES_PER_FRAME, packet, packet.Length)).ToArray())
                .ToList();
        }

        /// <summary>
        /// A lost OPUS packet is recovered from the in-band FEC of the packet after it, much closer to what was
        /// sent than concealment gets. A packet without FEC data recovers nothing.
        /// </summary>
        [Fact]
        public void OpusRecoversALostPacketFromInBandFecUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var format = AudioCommonlyUsedFormats.OpusWebRTC;
            var packets = EncodeWithInBandFec(12);
            const int lost = 8;
            Assert.Equal(SAMPLES_PER_FRAME, AudioEncoder.RecoverableSampleCount(packets[lost + 1], format));

            var all = new AudioEncoder(includeOpus: true);
            var recovering = new AudioEncoder(includeOpus: true);
            var concealing = new AudioEncoder(includeOpus: true);
            short[] sent = null;
            for (int i = 0; i <= lost; i++)
            {
                sent = all.DecodeAudio(packets[i], format);
                if (i < lost)
                {
                    recovering.DecodeAudio(packets[i], format);
                    concealing.DecodeAudio(packets[i], format);
                }
            }

            var recovered = new short[SAMPLES_PER_FRAME];
            var concealed = new short[SAMPLES_PER_FRAME];
            Assert.True(recovering.TryRecoverAudio(format, packets[lost + 1], recovered));
            Assert.True(concealing.TryConcealAudio(format, concealed));

            double Error(short[] made) => Math.Sqrt(made.Zip(sent, (m, s) => (double)(m - s) * (m - s)).Average());
            logger.LogDebug("Error of the recovered audio {Recovered:F0}, of the concealed {Concealed:F0}.", Error(recovered), Error(concealed));
            Assert.True(Error(recovered) < 0.5 * Error(concealed), "The recovered audio is no closer than concealment.");

            var plain = EncodeTone(format, 3);
            Assert.Equal(0, AudioEncoder.RecoverableSampleCount(plain[1], format));
            Assert.False(new AudioEncoder(includeOpus: true).TryRecoverAudio(format, plain[1], new short[SAMPLES_PER_FRAME]));
            Assert.False(new AudioEncoder().TryRecoverAudio(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA), new byte[160], new short[160]));

            // A malformed packet, one that doesn't parse, carries nothing to recover.
            Assert.Equal(0, AudioEncoder.RecoverableSampleCount(new byte[] { 0x03 }, format));
        }

        /// <summary>
        /// The encoder comes from the factory once, for mono, and keeps the settings it came with, except the ones
        /// that follow the far end's maxplaybackrate.
        /// </summary>
        [Fact]
        public void OpusEncoderFromFactoryUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var made = new List<IOpusEncoder>();
            using var audioEncoder = new AudioEncoder(includeOpus: true)
            {
                OpusEncoderFactory = (sampleRate, channels) =>
                {
                    Assert.Equal(OPUS_CLOCK_RATE, sampleRate);
                    Assert.Equal(1, channels);
                    var encoder = CreateOpusEncoder(false);
                    encoder.Bitrate = 12000;
                    encoder.UseVBR = false;
                    made.Add(encoder);
                    return encoder;
                }
            };
            var format = new AudioFormat(AudioCodecsEnum.OPUS, 111, OPUS_CLOCK_RATE, 2, "maxplaybackrate=16000");
            var tone = CreateSineWavePcm(SAMPLES_PER_FRAME, OPUS_CLOCK_RATE, 300);

            // 12 kbit/s at a constant bitrate is 30 bytes for 20 ms.
            Assert.All(Enumerable.Range(0, 5).Select(_ => audioEncoder.EncodeAudio(tone, format)), packet => Assert.Equal(30, packet.Length));
            Assert.Equal(OpusBandwidth.OPUS_BANDWIDTH_WIDEBAND, Assert.Single(made).MaxBandwidth);
        }

        /// <summary>
        /// The decoder comes from the factory once, whether a packet, a lost one or one with in-band FEC is first, and
        /// the factory's decoder is the one that decodes them all.
        /// </summary>
        [Theory]
        [InlineData("decode")]
        [InlineData("conceal")]
        [InlineData("recover")]
        public void OpusDecoderFromFactoryUnitTest(string first)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var made = new List<IOpusDecoder>();
            using var audioEncoder = new AudioEncoder(includeOpus: true)
            {
                OpusDecoderFactory = (sampleRate, channels) =>
                {
                    var decoder = OpusCodecFactory.CreateDecoder(sampleRate, channels);
                    made.Add(decoder);
                    return decoder;
                }
            };
            var format = AudioCommonlyUsedFormats.OpusWebRTC;
            var packets = EncodeWithInBandFec(12);
            var output = new short[SAMPLES_PER_FRAME];

            void Receive(string how)
            {
                switch (how)
                {
                    case "decode": Assert.Equal(SAMPLES_PER_FRAME, audioEncoder.DecodeAudio(packets[8], format, output)); break;
                    case "conceal": Assert.True(audioEncoder.TryConcealAudio(format, output)); break;
                    case "recover": Assert.True(audioEncoder.TryRecoverAudio(format, packets[9], output)); break;
                }
            }

            Receive(first);
            Receive("decode");
            Receive("conceal");
            Receive("recover");
            Assert.Equal(1, Assert.Single(made).NumChannels);
            Assert.Equal(SAMPLES_PER_FRAME, made[0].LastPacketDuration);
        }
    }
}
