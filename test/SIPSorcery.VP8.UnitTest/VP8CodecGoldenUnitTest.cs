//-----------------------------------------------------------------------------
// Filename: VP8CodecGoldenUnitTest.cs
//
// Description: Pins the exact bytes the VP8 encoder produces for a set of
// deterministic frame sequences, so that changes made purely to reduce memory
// allocations (re-used conversion and output buffers, encoding straight from
// the caller's planes, writing to a stream) can be shown not to change a single
// bit of the encoded output.
//
// The expected digests were produced by running this file, unchanged, against
// the encoder as it was before those changes (commit b293c065d). It only uses
// the array returning API that existed then, so it can be re-run against that
// commit to re-derive them. The exception is the four packed RGB scenarios
// (Bgr, Bgra, Rgb, Rgba), which were re-derived when PixelConverter moved to
// BT.601 limited range colour conversion and so changed the I420 they encode.
//
// Author(s):
// SIPSorcery contributors
//
// History:
// 06 Nov 2026  SIPSorcery contributors  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace Vpx.Net.UnitTest
{
    public class VP8CodecGoldenUnitTest
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;

        public VP8CodecGoldenUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// Name, expected SHA-256 of the length prefixed encoded frames.
        /// </summary>
        public static IEnumerable<object[]> GoldenScenarios()
        {
            foreach (var scenario in Vp8GoldenScenario.All)
            {
                yield return new object[] { scenario.Name, scenario.ExpectedDigest };
            }
        }

        /// <summary>
        /// The array returning encoder produces exactly the expected frames.
        /// </summary>
        [Theory]
        [MemberData(nameof(GoldenScenarios))]
        public void EncodeVideo_MatchesGoldenOutput(string scenarioName, string expectedDigest)
        {
            var scenario = Vp8GoldenScenario.Get(scenarioName);

            var frames = scenario.Run((codec, width, height, sample, pixelFormat) =>
                codec.EncodeVideo(width, height, sample, pixelFormat, VideoCodecsEnum.VP8));

            string digest = Vp8GoldenScenario.Digest(frames);
            _output.WriteLine($"{scenarioName}: {frames.Count} frames, {Vp8GoldenScenario.TotalLength(frames)} bytes, digest {digest}");

            Assert.Equal(expectedDigest, digest);
        }
    }

    /// <summary>
    /// A deterministic sequence of raw frames fed to a freshly configured <see cref="VP8Codec"/>.
    /// </summary>
    public sealed class Vp8GoldenScenario
    {
        public delegate byte[] EncodeOne(VP8Codec codec, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat);

        public string Name { get; private set; }
        public string ExpectedDigest { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public VideoPixelFormatsEnum PixelFormat { get; private set; }
        public int FrameCount { get; private set; }
        public int KeyframeInterval { get; private set; } = 30;
        /// <summary>A fixed quantiser, or -1 for the rate control.</summary>
        public int BaseQIndex { get; private set; } = -1;
        public int TargetBitrateKbps { get; private set; }
        public int Threads { get; private set; } = 1;
        public int ForceKeyFrameAt { get; private set; } = -1;

        public static readonly Vp8GoldenScenario[] All =
        {
            // One keyframe and then inter frames, default settings.
            new Vp8GoldenScenario { Name = "I420_64x48_Default", Width = 64, Height = 48, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 12,
                ExpectedDigest = "9D90E48FBC3A2BC94224070E84EACA73628A9D43C09A55D8A432650BC5374936" },
            // Short GOP, a forced key frame part way through and a non default quantizer.
            new Vp8GoldenScenario { Name = "I420_176x144_Gop4_Forced", Width = 176, Height = 144, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 10,
                KeyframeInterval = 4, BaseQIndex = 60, ForceKeyFrameAt = 6,
                ExpectedDigest = "DD53A43B6DF9AFB426ADF6AD625E8BBD796B48C20412166A5EC8EE1C092D3462" },
            // The quantizer extremes, which give the largest and smallest frames.
            new Vp8GoldenScenario { Name = "I420_96x64_Q0", Width = 96, Height = 64, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 4, BaseQIndex = 0,
                ExpectedDigest = "300F50C5BC5210388136644AE3DCCE80C874BA23F5EC4C66E1B1F4C5AA9ADE75" },
            new Vp8GoldenScenario { Name = "I420_96x64_Q127", Width = 96, Height = 64, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 4, BaseQIndex = 127,
                ExpectedDigest = "33E0EF54F9D51A7E043A930B3DAF18CEE247C815AACCB7E7DD80A6EEE397E8D5" },
            // Every frame a key frame.
            new Vp8GoldenScenario { Name = "I420_80x64_AllKeyframes", Width = 80, Height = 64, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 4, KeyframeInterval = 1,
                ExpectedDigest = "CC316B16815140D648262ACF0B65043C68EC8172D3984CE3B147E62932F2E4F7" },
            // Each input format that is converted to I420 before encoding.
            new Vp8GoldenScenario { Name = "Bgr_160x96", Width = 160, Height = 96, PixelFormat = VideoPixelFormatsEnum.Bgr, FrameCount = 5,
                ExpectedDigest = "6C102DB165EA87C63B16606CA006D5C9460D652DEDAA1D20557F4CBE32F5E46D" },
            new Vp8GoldenScenario { Name = "Bgra_160x96", Width = 160, Height = 96, PixelFormat = VideoPixelFormatsEnum.Bgra, FrameCount = 5,
                ExpectedDigest = "5B105C44843A10204344F4BB6770D39BA13BFA6C0E5F153D918E2454AE5EB299" },
            new Vp8GoldenScenario { Name = "Rgb_160x96", Width = 160, Height = 96, PixelFormat = VideoPixelFormatsEnum.Rgb, FrameCount = 5,
                ExpectedDigest = "0B2AA6FDECDD0ED3DD0E9FFCAAA1DACF844D6A86CFA82BBE9458E5EB3EDFD0FB" },
            new Vp8GoldenScenario { Name = "Rgba_160x96", Width = 160, Height = 96, PixelFormat = VideoPixelFormatsEnum.Rgba, FrameCount = 5,
                ExpectedDigest = "3B614B8C767E3467878CE87F5DDAE0EDD1F58F83BA686E0F52BCDD0E81EE1EDE" },
            new Vp8GoldenScenario { Name = "NV12_160x96", Width = 160, Height = 96, PixelFormat = VideoPixelFormatsEnum.NV12, FrameCount = 5,
                ExpectedDigest = "163053830FF95C68F6E5911DF8AAB478FE1951FF0BA5224AD36464EEB521C6CD" },
            // Sizes that aren't whole macroblocks.
            new Vp8GoldenScenario { Name = "I420_97x61", Width = 97, Height = 61, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 5,
                ExpectedDigest = "6EF5BD37F10E431068F77316AC195033293925D1F366FF2A94823C6C648CD47B" },
            new Vp8GoldenScenario { Name = "Bgr_161x91", Width = 161, Height = 91, PixelFormat = VideoPixelFormatsEnum.Bgr, FrameCount = 5,
                ExpectedDigest = "0F5A9F0A4B3ADA6CD279B9836B6A13B0A62CF41B128C0A0D73DD2CAE7E33C41C" },
            // A bitrate low enough to make the rate control work for it, and row threads.
            new Vp8GoldenScenario { Name = "I420_320x240_200k_2Threads", Width = 320, Height = 240, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 12,
                TargetBitrateKbps = 200, Threads = 2, ExpectedDigest = "377D684F8CBBD5D424AA0FB70AEF2F99B66F6619F15C9785FEEAA83F6DAD4669" },
            // A realistic size.
            new Vp8GoldenScenario { Name = "I420_640x480", Width = 640, Height = 480, PixelFormat = VideoPixelFormatsEnum.I420, FrameCount = 3,
                ExpectedDigest = "3AB2B80D20580B9A3DFC3F008FFA9987E44CB7045E15CCC3D14B72895B3EA762" },
        };

        /// <summary>
        /// An ad hoc scenario, with default codec settings and no pinned digest, for tests that compare outputs.
        /// </summary>
        public static Vp8GoldenScenario Create(string name, int width, int height, VideoPixelFormatsEnum pixelFormat, int frameCount) =>
            new Vp8GoldenScenario { Name = name, Width = width, Height = height, PixelFormat = pixelFormat, FrameCount = frameCount };

        public static Vp8GoldenScenario Get(string name)
        {
            foreach (var scenario in All)
            {
                if (scenario.Name == name)
                {
                    return scenario;
                }
            }

            throw new ArgumentException($"Unknown scenario {name}.", nameof(name));
        }

        public VP8Codec CreateCodec() => new VP8Codec
        {
            KeyframeIntervalFrames = KeyframeInterval,
            BaseQIndex = BaseQIndex,
            TargetBitrateKbps = TargetBitrateKbps,
            Threads = Threads,
            // The rate control follows the frames' times, so without this the output would follow the clock.
            FrameRate = 30,
        };

        /// <summary>
        /// Encodes the scenario's frames with a new codec, using <paramref name="encode"/> for each frame.
        /// </summary>
        public List<byte[]> Run(EncodeOne encode)
        {
            var codec = CreateCodec();
            var encoded = new List<byte[]>();

            for (int i = 0; i < FrameCount; i++)
            {
                if (i == ForceKeyFrameAt)
                {
                    codec.ForceKeyFrame();
                }

                encoded.Add(encode(codec, Width, Height, CreateFrame(i), PixelFormat));
            }

            return encoded;
        }

        /// <summary>
        /// Creates frame <paramref name="index"/> of the scenario: a gradient that moves a little each frame, a block
        /// that moves faster and some noise, so key frames, inter frames and the choice between them for each
        /// macroblock all have something to work on.
        /// </summary>
        public byte[] CreateFrame(int index)
        {
            int w = Width, h = Height;
            // The pixel format is part of the seed so each conversion path gets different content.
            uint seed = (uint)(0x9E3779B9 ^ (index * 0x85EBCA6B) ^ (w << 16) ^ h ^ ((int)PixelFormat << 8));

            switch (PixelFormat)
            {
                case VideoPixelFormatsEnum.I420:
                    {
                        int cw = (w + 1) / 2, ch = (h + 1) / 2;
                        var frame = new byte[w * h + 2 * cw * ch];
                        FillLuma(frame, 0, w, h, index, ref seed);
                        FillChroma(frame, w * h, cw, ch, index, 1, ref seed);
                        FillChroma(frame, w * h + cw * ch, cw, ch, index, 1, ref seed);
                        return frame;
                    }
                case VideoPixelFormatsEnum.NV12:
                    {
                        var frame = new byte[w * h * 3 / 2];
                        FillLuma(frame, 0, w, h, index, ref seed);
                        // Interleaved U and V.
                        FillChroma(frame, w * h, w, h / 2, index, 1, ref seed);
                        return frame;
                    }
                default:
                    {
                        int bytesPerPixel = (PixelFormat == VideoPixelFormatsEnum.Bgra || PixelFormat == VideoPixelFormatsEnum.Rgba) ? 4 : 3;
                        var frame = new byte[w * h * bytesPerPixel];
                        for (int y = 0; y < h; y++)
                        {
                            for (int x = 0; x < w; x++)
                            {
                                int p = (y * w + x) * bytesPerPixel;
                                bool inBlock = InMovingBlock(x, y, w, h, index);
                                frame[p] = (byte)(inBlock ? 30 : (x * 2 + index * 3));
                                frame[p + 1] = (byte)(inBlock ? 220 : (y * 3 + index));
                                frame[p + 2] = (byte)((x + y) + (Next(ref seed) & 0x0F));
                                if (bytesPerPixel == 4)
                                {
                                    frame[p + 3] = 0xFF;
                                }
                            }
                        }
                        return frame;
                    }
            }
        }

        private static void FillLuma(byte[] frame, int offset, int w, int h, int index, ref uint seed)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int value = InMovingBlock(x, y, w, h, index) ? 235 : (x + y * 2 + index * 4) & 0xFF;
                    value += (int)(Next(ref seed) & 0x07) - 3;
                    frame[offset + y * w + x] = (byte)Math.Max(0, Math.Min(255, value));
                }
            }
        }

        private static void FillChroma(byte[] frame, int offset, int w, int h, int index, int step, ref uint seed)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += step)
                {
                    frame[offset + y * w + x] = (byte)(128 + ((x - y + index) & 0x1F) - 16 + (int)(Next(ref seed) & 0x03));
                }
            }
        }

        private static bool InMovingBlock(int x, int y, int w, int h, int index)
        {
            int bx = (index * 7) % Math.Max(1, w - 16);
            int by = (index * 5) % Math.Max(1, h - 16);
            return x >= bx && x < bx + 16 && y >= by && y < by + 16;
        }

        private static uint Next(ref uint state)
        {
            // xorshift32
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        /// <summary>
        /// SHA-256 over the frames, each prefixed with its length, as upper case hex.
        /// </summary>
        public static string Digest(IList<byte[]> frames)
        {
            using (var ms = new MemoryStream())
            {
                var lengthPrefix = new byte[4];

                foreach (var frame in frames)
                {
                    int length = frame?.Length ?? -1;
                    lengthPrefix[0] = (byte)(length >> 24);
                    lengthPrefix[1] = (byte)(length >> 16);
                    lengthPrefix[2] = (byte)(length >> 8);
                    lengthPrefix[3] = (byte)length;
                    ms.Write(lengthPrefix, 0, 4);

                    if (frame != null)
                    {
                        ms.Write(frame, 0, frame.Length);
                    }
                }

                using (var sha = SHA256.Create())
                {
                    return BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", string.Empty);
                }
            }
        }

        public static long TotalLength(IList<byte[]> frames)
        {
            long total = 0;
            foreach (var frame in frames)
            {
                total += frame?.Length ?? 0;
            }
            return total;
        }
    }
}
