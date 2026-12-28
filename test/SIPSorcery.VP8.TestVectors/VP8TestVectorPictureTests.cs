//-----------------------------------------------------------------------------
// Filename: VP8TestVectorPictureTests.cs
//
// Description: Checks the pictures the VP8 decoder makes from the test vectors
// against libvpx's.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026	Claude	Created.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Xunit;

namespace Vpx.Net.TestVectors
{
    public unsafe class VP8TestVectorPictureTests
    {
        private const string VectorFolder = "TestVectors";
        private const string DigestFile = "libvpx.md5";

        /// <summary>The vectors and digests listed in libvpx.md5.</summary>
        public static IEnumerable<object[]> Vectors() =>
            File.ReadLines(Path.Combine(VectorFolder, DigestFile))
                .Where(line => line.Length > 0 && line[0] != '#')
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Select(parts => new object[] { parts[1], parts[0] });

        /// <summary>
        /// Every vector decodes to exactly the pictures libvpx decodes it to.
        /// </summary>
        [Theory]
        [MemberData(nameof(Vectors))]
        public void DecodesToLibvpxPictures(string vector, string expectedMd5)
        {
            var ivf = IvfReader.FromFile(Path.Combine(VectorFolder, vector));

            var decoder = new vpx_codec_ctx_t();
            Assert.Equal(vpx_codec_err_t.VPX_CODEC_OK, vpx_decoder.vpx_codec_dec_init(
                decoder, vp8_dx.vpx_codec_vp8_dx(), new vpx_codec_dec_cfg_t { threads = 1 }, 0));

            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

            foreach (var frame in ivf.Frames)
            {
                fixed (byte* data = frame.Data)
                {
                    Assert.Equal(vpx_codec_err_t.VPX_CODEC_OK,
                        vpx_decoder.vpx_codec_decode(decoder, data, frame.Size, IntPtr.Zero, 0));
                }

                // A frame can be marked as not to be shown, and then there is no picture.
                var img = vpx_decoder.vpx_codec_get_frame(decoder, IntPtr.Zero);
                if (img != null)
                {
                    AppendPlane(md5, img, 0, img.d_w, img.d_h);
                    AppendPlane(md5, img, 1, (img.d_w + 1) / 2, (img.d_h + 1) / 2);
                    AppendPlane(md5, img, 2, (img.d_w + 1) / 2, (img.d_h + 1) / 2);
                }
            }

            vpx_codec.vpx_codec_destroy(decoder);

            Assert.Equal(expectedMd5, Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant());
        }

        /// <summary>
        /// Every vector in the folder has a digest, so one added later is not left unchecked.
        /// </summary>
        [Fact]
        public void EveryVectorHasADigest()
        {
            var files = Directory.GetFiles(VectorFolder, "*.ivf").Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal);
            var listed = Vectors().Select(v => (string)v[0]).OrderBy(x => x, StringComparer.Ordinal);

            Assert.Equal(files, listed);
        }

        private static void AppendPlane(IncrementalHash md5, vpx_image_t img, int plane, uint width, uint height)
        {
            for (uint row = 0; row < height; row++)
            {
                md5.AppendData(new ReadOnlySpan<byte>(img.planes[plane] + row * img.stride[plane], (int)width));
            }
        }
    }
}
