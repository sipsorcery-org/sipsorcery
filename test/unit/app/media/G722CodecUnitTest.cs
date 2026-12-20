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
        /// G722 is defined bit for bit, so whatever is done to the code what it produces can't change.
        /// The hashes are of what the codec produced before it was optimised.
        /// </summary>
        [Theory]
        [InlineData(64000, G722Flags.None, "ADB85CAF91464D07", "8046033DE2A06490")]
        [InlineData(56000, G722Flags.None, "E4FF9123197128F9", "945DBC5DC042AC59")]
        [InlineData(48000, G722Flags.Packed, "18CCC3B38F5E40C6", "6FEC03DFB644F545")]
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
