//-----------------------------------------------------------------------------
// Filename: G722CodecUnitTest.cs
//
// Description: Unit tests for the G722 codec.
//
// History:
// 20 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Security.Cryptography;
using Xunit;

namespace SIPSorcery.Media.UnitTests
{
    [Trait("Category", "unit")]
    public class G722CodecUnitTest
    {
        /// <summary>
        /// G722 is defined bit for bit. At 64, 56 and 48 kbit/s the hashes are those of the ITU-T reference
        /// (the G.191 STL encoder and decoder, modes 1 to 3) for the same signal, which goes over the top
        /// at times; at 8 kHz, where G722 isn't the ITU-T codec, those of what the codec produced before.
        /// </summary>
        [Theory]
        [InlineData(64000, G722Flags.None, "175CE6CEDE714646", "F1E3E6996B1634D6")]
        [InlineData(56000, G722Flags.None, "5B05386664FE858E", "E9B7D8E21D3C09CC")]
        [InlineData(48000, G722Flags.Packed, "7CF3FF20D8CD236D", "F655518A6869F238")]
        [InlineData(64000, G722Flags.SampleRate8000, "CA93744FDDFD3A73", "3DE5418BAA482134")]
        public void OutputIsBitExactUnitTest(int bitRate, G722Flags flags, string expectedPackets, string expectedAudio)
        {
            var codec = new G722Codec();
            var encoderState = new G722CodecState(bitRate, flags);
            var decoderState = new G722CodecState(bitRate, flags);
            var encoded = new MemoryStream();
            var decoded = new MemoryStream();

            foreach (var pcm in CreateFrames(100, 320))
            {
                var packet = new byte[pcm.Length];
                int packetLength = codec.Encode(encoderState, packet, pcm, pcm.Length);
                encoded.Write(packet, 0, packetLength);

                var output = new short[packetLength * 4];
                int samples = codec.Decode(decoderState, output, packet, packetLength);
                var bytes = new byte[samples * sizeof(short)];
                Buffer.BlockCopy(output, 0, bytes, 0, bytes.Length);
                decoded.Write(bytes, 0, bytes.Length);
            }

            Assert.Equal((expectedPackets, expectedAudio), (Hash(encoded), Hash(decoded)));
        }

        /// <summary>
        /// A sawtooth that glides and swells, with noise, that goes over the top at times. Integers
        /// only, so that it's the same everywhere.
        /// </summary>
        private static short[][] CreateFrames(int count, int length)
        {
            var frames = new short[count][];
            uint random = 1;
            int phase = 0;
            for (int f = 0, n = 0; f < count; f++)
            {
                frames[f] = new short[length];
                for (int i = 0; i < length; i++, n++)
                {
                    random = unchecked(random * 1664525 + 1013904223);
                    phase = (phase + 500 + n / 20 % 900) & 0xffff;
                    int swell = Math.Abs(n % 12000 - 6000);
                    int sample = (phase - 32768) * swell / 5000 + (int)(random >> 21) - 1024;
                    frames[f][i] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, sample));
                }
            }
            return frames;
        }

        private static string Hash(MemoryStream stream)
        {
            using (var sha256 = SHA256.Create())
            {
                return BitConverter.ToString(sha256.ComputeHash(stream.ToArray())).Replace("-", "").Substring(0, 16);
            }
        }
    }
}
