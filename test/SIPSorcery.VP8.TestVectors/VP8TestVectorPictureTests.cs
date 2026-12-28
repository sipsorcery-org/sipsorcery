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
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace Vpx.Net.TestVectors
{
    public class VP8TestVectorPictureTests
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
            using var codec = new VP8Codec();
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

            foreach (byte[] frame in SIPSorcery.VP8.TestVectors.Ivf.Read(Path.Combine(VectorFolder, vector)).Frames)
            {
                // A frame can be marked as not to be shown, and then there is no picture.
                foreach (var sample in codec.DecodeVideo(frame, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8))
                {
                    md5.AppendData(sample.Sample);
                }
                Assert.False(codec.KeyFrameRequired);
            }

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
    }
}
