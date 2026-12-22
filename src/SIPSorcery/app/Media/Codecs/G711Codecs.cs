//-----------------------------------------------------------------------------
// Filename: G711Codecs.cs
//
// Description: G711 PCMU and PCMA codecs.
//
// Note: Copied verbatim from the NAudio project, 
// see https://github.com/naudio/NAudio.
//
// Author(s):
// NAudio Contributors
//
// History:
// 21 Apr 2020  Aaron Clauson   Copied code added to this project.
//
// License: 
// MS_PL Microsoft Public License.
//-----------------------------------------------------------------------------

using System;
#if NET8_0_OR_GREATER
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif

namespace SIPSorcery.Media
{
    /// <summary>
    /// mu-law encoder
    /// based on code from:
    /// http://hazelware.luggle.com/tutorials/mulawcompression.html
    /// </summary>
    public static class MuLawEncoder
    {
        private const int cBias = 0x84;
        private const int cClip = 32635;

        private static readonly byte[] MuLawCompressTable = new byte[256]
        {
             0,0,1,1,2,2,2,2,3,3,3,3,3,3,3,3,
             4,4,4,4,4,4,4,4,4,4,4,4,4,4,4,4,
             5,5,5,5,5,5,5,5,5,5,5,5,5,5,5,5,
             5,5,5,5,5,5,5,5,5,5,5,5,5,5,5,5,
             6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,
             6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,
             6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,
             6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,6,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,7,7,7,7,7,7,7,7
        };

        /// <summary>
        /// Encodes a single 16 bit sample to mu-law
        /// </summary>
        /// <param name="sample">16 bit PCM sample</param>
        /// <returns>mu-law encoded byte</returns>
        public static byte LinearToMuLawSample(short sample)
        {
            int sign = (sample >> 8) & 0x80;
            // A negative sample's magnitude is ~sample, as in the ITU-T reference (G.191 STL): the 16 bit range is
            // symmetric about -1/2, so -1 is the counterpart of 0 and -32768 that of 32767.
            int magnitude = sign != 0 ? ~sample : sample;
            if (magnitude > cClip)
            {
                magnitude = cClip;
            }
            magnitude += cBias;
            int exponent = (int)MuLawCompressTable[(magnitude >> 7) & 0xFF];
            int mantissa = (magnitude >> (exponent + 3)) & 0x0F;
            int compressedByte = ~(sign | (exponent << 4) | mantissa);

            return (byte)compressedByte;
        }

        /// <summary>
        /// Encodes 16 bit samples to mu-law, one code for each.
        /// </summary>
        /// <param name="samples">16 bit PCM samples</param>
        /// <param name="codes">mu-law codes, at least as many as the samples</param>
        public static void LinearToMuLaw(ReadOnlySpan<short> samples, Span<byte> codes)
        {
            codes = codes.Slice(0, samples.Length);
            int i = 0;
#if NET8_0_OR_GREATER
            i = G711Lanes.Encode<G711Lanes.MuLaw>(samples, codes);
#endif
            for (; i < samples.Length; i++)
            {
                codes[i] = LinearToMuLawSample(samples[i]);
            }
        }
    }

    /// <summary>
    /// A-law encoder
    /// </summary>
    public static class ALawEncoder
    {
        private const int cBias = 0x84;
        private const int cClip = 32635;
        private static readonly byte[] ALawCompressTable = new byte[128]
        {
             1,1,2,2,3,3,3,3,
             4,4,4,4,4,4,4,4,
             5,5,5,5,5,5,5,5,
             5,5,5,5,5,5,5,5,
             6,6,6,6,6,6,6,6,
             6,6,6,6,6,6,6,6,
             6,6,6,6,6,6,6,6,
             6,6,6,6,6,6,6,6,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7,
             7,7,7,7,7,7,7,7
        };

        /// <summary>
        /// Encodes a single 16 bit sample to a-law
        /// </summary>
        /// <param name="sample">16 bit PCM sample</param>
        /// <returns>a-law encoded byte</returns>
        public static byte LinearToALawSample(short sample)
        {
            int sign;
            int exponent;
            int mantissa;
            byte compressedByte;

            sign = ((~sample) >> 8) & 0x80;
            // A negative sample's magnitude is ~sample, as in the ITU-T reference (G.191 STL): the 16 bit range is
            // symmetric about -1/2, so -1 is the counterpart of 0 and -32768 that of 32767.
            int magnitude = sign == 0 ? ~sample : sample;
            if (magnitude > cClip)
            {
                magnitude = cClip;
            }
            if (magnitude >= 256)
            {
                exponent = (int)ALawCompressTable[(magnitude >> 8) & 0x7F];
                mantissa = (magnitude >> (exponent + 3)) & 0x0F;
                compressedByte = (byte)((exponent << 4) | mantissa);
            }
            else
            {
                compressedByte = (byte)(magnitude >> 4);
            }
            compressedByte ^= (byte)(sign ^ 0x55);
            return compressedByte;
        }

        /// <summary>
        /// Encodes 16 bit samples to a-law, one code for each.
        /// </summary>
        /// <param name="samples">16 bit PCM samples</param>
        /// <param name="codes">a-law codes, at least as many as the samples</param>
        public static void LinearToALaw(ReadOnlySpan<short> samples, Span<byte> codes)
        {
            codes = codes.Slice(0, samples.Length);
            int i = 0;
#if NET8_0_OR_GREATER
            i = G711Lanes.Encode<G711Lanes.ALaw>(samples, codes);
#endif
            for (; i < samples.Length; i++)
            {
                codes[i] = LinearToALawSample(samples[i]);
            }
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// A-law and mu-law in the lanes of vectors, with the same codes and samples as the tables and the
    /// per-sample methods. A sample's segment and the four bits under its leading one are the exponent and
    /// the top of the mantissa of the sample as a float: its bits shifted right by 19 are 16 times
    /// (127 + the position of the leading one), plus those four bits. Decoding goes the other way: the
    /// seven bits of a code under its sign, shifted left by 19, with the half step under them, are the bits
    /// of the float at the middle of the code's interval; adding 2^23 to it leaves its value in the low bits.
    /// Only the floats need 32 bit lanes; the rest is done in 16 bit lanes, twice as many.
    /// </summary>
    internal static class G711Lanes
    {
        internal interface ILaw
        {
            /// <summary>
            /// What is added to a magnitude before coding, and taken from the middle of a code's interval.
            /// </summary>
            static abstract ushort Bias { get; }

            /// <summary>
            /// The code of each magnitude, before the sign and the bits that are flipped, from the segment and
            /// four bits of its float.
            /// </summary>
            static abstract Vector<short> Codes(Vector<short> segments, Vector<short> magnitudes);

            /// <summary>
            /// The magnitude of each code's sample, from the middle of its interval less the bias and the
            /// seven bits under its sign once xored with Flip.
            /// </summary>
            static abstract Vector<short> Magnitudes(Vector<short> middles, Vector<short> codes);

            /// <summary>
            /// What a positive sample's code is xored with; a negative one's is xored with it less 0x80.
            /// </summary>
            static abstract short Flip { get; }
        }

        // 16 times 134, the float exponent of 128 to 255.
        const short SEGMENT_ONE = 2144;

        // The bits of the float 132: exponent 134, and the half step of a code under its four bits.
        const uint CODE_ZERO = (134 << 23) | (1 << 18);

        // A float of 2^23 or more, less than 2^24, holds its whole value in the low 23 bits.
        const float WHOLE = 1 << 23;

        // The lanes of a Vector<short> seen as a Vector<int> hold pairs: the even lane in the low half, the odd
        // one in the high half. Each half is worked on where it is and the halves are put back together, so
        // the 16 bit lanes keep their order with no widening or narrowing, which on x86 cross the 128 bit halves.
        const int LOW_HALF = 0xFFFF;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector<short> Pairs(Vector<int> even, Vector<int> odd) =>
            Vector.AsVectorInt16(Vector.ConditionalSelect(new Vector<int>(LOW_HALF), even, odd));

        // The segment and four bits of each magnitude's float, from 16 bit unsigned magnitudes.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector<short> Segments(Vector<ushort> magnitudes)
        {
            var pairs = Vector.AsVectorInt32(magnitudes);
            var even = Vector.AsVectorInt32(Vector.ConvertToSingle(pairs & new Vector<int>(LOW_HALF)));
            var odd = Vector.AsVectorInt32(Vector.ConvertToSingle(Vector.ShiftRightLogical(pairs, 16)));
            return Pairs(Vector.ShiftRightLogical(even, 19), Vector.ShiftRightLogical(odd, 3));
        }

        // The middle of each code's interval less the bias, from its seven bits: the top half of its float's bits
        // is the seven bits shifted left by 3, plus the top half of CODE_ZERO (whose bottom half is 0).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector<short> Middles(Vector<short> codes, Vector<float> whole)
        {
            var pairs = Vector.AsVectorInt32(Vector.ShiftLeft(codes, 3) + new Vector<short>((short)(CODE_ZERO >> 16)));
            var even = Vector.AsVectorInt32(Vector.AsVectorSingle(Vector.ShiftLeft(pairs, 16)) + whole);
            var odd = Vector.AsVectorInt32(Vector.AsVectorSingle(Vector.AndNot(pairs, new Vector<int>(LOW_HALF))) + whole);
            return Pairs(even, Vector.ShiftLeft(odd, 16));
        }

        internal struct ALaw : ILaw
        {
            public static ushort Bias => 0;

            // Segment 0 and 1 are magnitude >> 4, 0 to 31; from 256 on, the float. Under 256 the float's
            // segment is negative.
            public static Vector<short> Codes(Vector<short> segments, Vector<short> magnitudes) =>
                Vector.Max(segments, Vector.Min(Vector.ShiftRightArithmetic(magnitudes, 4), new Vector<short>(15)));

            // Segment 0 has no leading one: its magnitude is 16 times the code, plus the half step.
            public static Vector<short> Magnitudes(Vector<short> middles, Vector<short> codes) =>
                Vector.ConditionalSelect(Vector.LessThan(codes, new Vector<short>(16)), Vector.ShiftLeft(codes, 4) + new Vector<short>(8), middles);

            public static short Flip => 0xD5;
        }

        internal struct MuLaw : ILaw
        {
            // The magnitude with the bias is 128 at least, and fits 16 bits unsigned.
            public static ushort Bias => 132;

            // At 32768 and over it's clipped to the loudest code.
            public static Vector<short> Codes(Vector<short> segments, Vector<short> magnitudes) =>
                Vector.Min(segments, new Vector<short>(127));

            public static Vector<short> Magnitudes(Vector<short> middles, Vector<short> codes) => middles;

            public static short Flip => 0xFF;
        }

        /// <summary>
        /// Encodes as many samples as fill whole vectors of codes, and says how many. The codes are at least as
        /// many as the samples.
        /// </summary>
        internal static int Encode<TLaw>(ReadOnlySpan<short> samples, Span<byte> codes) where TLaw : ILaw
        {
            nuint i = 0;
            if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                var flip = new Vector<short>(TLaw.Flip);
                ref short from = ref MemoryMarshal.GetReference(samples);
                ref byte to = ref MemoryMarshal.GetReference(codes);
                for (; i + (nuint)Vector<byte>.Count <= (nuint)samples.Length; i += (nuint)Vector<byte>.Count)
                {
                    var first = Codes<TLaw>(Vector.LoadUnsafe(ref from, i), flip);
                    var second = Codes<TLaw>(Vector.LoadUnsafe(ref from, i + (nuint)Vector<short>.Count), flip);
                    Vector.AsVectorByte(Vector.Narrow(first, second)).StoreUnsafe(ref to, i);
                }
            }
            return (int)i;
        }

        static Vector<short> Codes<TLaw>(Vector<short> samples, Vector<short> flip) where TLaw : ILaw
        {
            var sign = Vector.ShiftRightArithmetic(samples, 15);
            // ~sample for a negative sample, as in LinearToALawSample and LinearToMuLawSample
            var magnitudes = samples ^ sign;
            var biased = TLaw.Bias == 0 ? Vector.AsVectorUInt16(magnitudes) : Vector.AsVectorUInt16(magnitudes) + new Vector<ushort>(TLaw.Bias);
            var segments = Segments(biased) - new Vector<short>(SEGMENT_ONE);
            return TLaw.Codes(segments, magnitudes) ^ flip ^ (sign & new Vector<short>(0x80));
        }

        /// <summary>
        /// Decodes as many codes as fill whole vectors, and says how many. The samples are at least as many as
        /// the codes.
        /// </summary>
        internal static int Decode<TLaw>(ReadOnlySpan<byte> codes, Span<short> samples) where TLaw : ILaw
        {
            nuint i = 0;
            if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                ref byte from = ref MemoryMarshal.GetReference(codes);
                ref short to = ref MemoryMarshal.GetReference(samples);
                // Without its top bit Flip is never all ones, a constant the JIT would make again in the loop
                // (on some x86 cores that took twice the time). A code flipped so is negative where its sample is
                // positive, in both laws.
                var flip = new Vector<byte>((byte)(TLaw.Flip ^ 0x80));
                var whole = new Vector<float>(WHOLE - TLaw.Bias);
                for (; i + (nuint)Vector<byte>.Count <= (nuint)codes.Length; i += (nuint)Vector<byte>.Count)
                {
                    Vector.Widen(Vector.AsVectorSByte(Vector.LoadUnsafe(ref from, i) ^ flip), out Vector<short> first, out Vector<short> second);
                    Samples<TLaw>(first, whole).StoreUnsafe(ref to, i);
                    Samples<TLaw>(second, whole).StoreUnsafe(ref to, i + (nuint)Vector<short>.Count);
                }
            }
            return (int)i;
        }

        static Vector<short> Samples<TLaw>(Vector<short> flipped, Vector<float> whole) where TLaw : ILaw
        {
            var sevenBits = flipped & new Vector<short>(0x7F);
            var magnitudes = TLaw.Magnitudes(Middles(sevenBits, whole), sevenBits);
            // -1 where the sample is positive: -1 - ~magnitude is the magnitude, 0 - magnitude its negative.
            var positive = Vector.ShiftRightArithmetic(flipped, 15);
            return positive - (magnitudes ^ positive);
        }
    }
#endif

    /// <summary>
    /// a-law decoder
    /// based on code from:
    /// http://hazelware.luggle.com/tutorials/mulawcompression.html
    /// </summary>
    public class ALawDecoder
    {
        /// <summary>
        /// only 512 bytes required, so just use a lookup
        /// </summary>
        private static readonly short[] ALawDecompressTable = new short[256]
        {
             -5504, -5248, -6016, -5760, -4480, -4224, -4992, -4736,
             -7552, -7296, -8064, -7808, -6528, -6272, -7040, -6784,
             -2752, -2624, -3008, -2880, -2240, -2112, -2496, -2368,
             -3776, -3648, -4032, -3904, -3264, -3136, -3520, -3392,
             -22016,-20992,-24064,-23040,-17920,-16896,-19968,-18944,
             -30208,-29184,-32256,-31232,-26112,-25088,-28160,-27136,
             -11008,-10496,-12032,-11520,-8960, -8448, -9984, -9472,
             -15104,-14592,-16128,-15616,-13056,-12544,-14080,-13568,
             -344,  -328,  -376,  -360,  -280,  -264,  -312,  -296,
             -472,  -456,  -504,  -488,  -408,  -392,  -440,  -424,
             -88,   -72,   -120,  -104,  -24,   -8,    -56,   -40,
             -216,  -200,  -248,  -232,  -152,  -136,  -184,  -168,
             -1376, -1312, -1504, -1440, -1120, -1056, -1248, -1184,
             -1888, -1824, -2016, -1952, -1632, -1568, -1760, -1696,
             -688,  -656,  -752,  -720,  -560,  -528,  -624,  -592,
             -944,  -912,  -1008, -976,  -816,  -784,  -880,  -848,
              5504,  5248,  6016,  5760,  4480,  4224,  4992,  4736,
              7552,  7296,  8064,  7808,  6528,  6272,  7040,  6784,
              2752,  2624,  3008,  2880,  2240,  2112,  2496,  2368,
              3776,  3648,  4032,  3904,  3264,  3136,  3520,  3392,
              22016, 20992, 24064, 23040, 17920, 16896, 19968, 18944,
              30208, 29184, 32256, 31232, 26112, 25088, 28160, 27136,
              11008, 10496, 12032, 11520, 8960,  8448,  9984,  9472,
              15104, 14592, 16128, 15616, 13056, 12544, 14080, 13568,
              344,   328,   376,   360,   280,   264,   312,   296,
              472,   456,   504,   488,   408,   392,   440,   424,
              88,    72,   120,   104,    24,     8,    56,    40,
              216,   200,   248,   232,   152,   136,   184,   168,
              1376,  1312,  1504,  1440,  1120,  1056,  1248,  1184,
              1888,  1824,  2016,  1952,  1632,  1568,  1760,  1696,
              688,   656,   752,   720,   560,   528,   624,   592,
              944,   912,  1008,   976,   816,   784,   880,   848
        };

        /// <summary>
        /// Converts an a-law encoded byte to a 16 bit linear sample
        /// </summary>
        /// <param name="aLaw">a-law encoded byte</param>
        /// <returns>Linear sample</returns>
        public static short ALawToLinearSample(byte aLaw)
        {
            return ALawDecompressTable[aLaw];
        }

        /// <summary>
        /// Decodes a-law codes to 16 bit samples, one sample for each.
        /// </summary>
        /// <param name="codes">a-law codes</param>
        /// <param name="samples">16 bit PCM samples, at least as many as the codes</param>
        public static void ALawToLinear(ReadOnlySpan<byte> codes, Span<short> samples)
        {
            samples = samples.Slice(0, codes.Length);
            int i = 0;
#if NET8_0_OR_GREATER
            i = G711Lanes.Decode<G711Lanes.ALaw>(codes, samples);
#endif
            for (; i < codes.Length; i++)
            {
                samples[i] = ALawDecompressTable[codes[i]];
            }
        }
    }

    /// <summary>
    /// mu-law decoder
    /// based on code from:
    /// http://hazelware.luggle.com/tutorials/mulawcompression.html
    /// </summary>
    public static class MuLawDecoder
    {
        /// <summary>
        /// only 512 bytes required, so just use a lookup
        /// </summary>
        private static readonly short[] MuLawDecompressTable = new short[256]
        {
             -32124,-31100,-30076,-29052,-28028,-27004,-25980,-24956,
             -23932,-22908,-21884,-20860,-19836,-18812,-17788,-16764,
             -15996,-15484,-14972,-14460,-13948,-13436,-12924,-12412,
             -11900,-11388,-10876,-10364, -9852, -9340, -8828, -8316,
              -7932, -7676, -7420, -7164, -6908, -6652, -6396, -6140,
              -5884, -5628, -5372, -5116, -4860, -4604, -4348, -4092,
              -3900, -3772, -3644, -3516, -3388, -3260, -3132, -3004,
              -2876, -2748, -2620, -2492, -2364, -2236, -2108, -1980,
              -1884, -1820, -1756, -1692, -1628, -1564, -1500, -1436,
              -1372, -1308, -1244, -1180, -1116, -1052,  -988,  -924,
               -876,  -844,  -812,  -780,  -748,  -716,  -684,  -652,
               -620,  -588,  -556,  -524,  -492,  -460,  -428,  -396,
               -372,  -356,  -340,  -324,  -308,  -292,  -276,  -260,
               -244,  -228,  -212,  -196,  -180,  -164,  -148,  -132,
               -120,  -112,  -104,   -96,   -88,   -80,   -72,   -64,
                -56,   -48,   -40,   -32,   -24,   -16,    -8,      0,
              32124, 31100, 30076, 29052, 28028, 27004, 25980, 24956,
              23932, 22908, 21884, 20860, 19836, 18812, 17788, 16764,
              15996, 15484, 14972, 14460, 13948, 13436, 12924, 12412,
              11900, 11388, 10876, 10364,  9852,  9340,  8828,  8316,
               7932,  7676,  7420,  7164,  6908,  6652,  6396,  6140,
               5884,  5628,  5372,  5116,  4860,  4604,  4348,  4092,
               3900,  3772,  3644,  3516,  3388,  3260,  3132,  3004,
               2876,  2748,  2620,  2492,  2364,  2236,  2108,  1980,
               1884,  1820,  1756,  1692,  1628,  1564,  1500,  1436,
               1372,  1308,  1244,  1180,  1116,  1052,   988,   924,
                876,   844,   812,   780,   748,   716,   684,   652,
                620,   588,   556,   524,   492,   460,   428,   396,
                372,   356,   340,   324,   308,   292,   276,   260,
                244,   228,   212,   196,   180,   164,   148,   132,
                120,   112,   104,    96,    88,    80,    72,    64,
                 56,    48,    40,    32,    24,    16,     8,     0
        };

        /// <summary>
        /// Converts a mu-law encoded byte to a 16 bit linear sample
        /// </summary>
        /// <param name="muLaw">mu-law encoded byte</param>
        /// <returns>Linear sample</returns>
        public static short MuLawToLinearSample(byte muLaw)
        {
            return MuLawDecompressTable[muLaw];
        }

        /// <summary>
        /// Decodes mu-law codes to 16 bit samples, one sample for each.
        /// </summary>
        /// <param name="codes">mu-law codes</param>
        /// <param name="samples">16 bit PCM samples, at least as many as the codes</param>
        public static void MuLawToLinear(ReadOnlySpan<byte> codes, Span<short> samples)
        {
            samples = samples.Slice(0, codes.Length);
            int i = 0;
#if NET8_0_OR_GREATER
            i = G711Lanes.Decode<G711Lanes.MuLaw>(codes, samples);
#endif
            for (; i < codes.Length; i++)
            {
                samples[i] = MuLawDecompressTable[codes[i]];
            }
        }
    }
}
