//-----------------------------------------------------------------------------
// Filename: CodecTests.cs
//
// Description: Decodes the test streams through AV1VideoEncoder, the class apps
// use, and compares its I420 with the C decoder's frames; and temporal layers dropped,
// as an SFU does.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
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

namespace SIPSorcery.AV1.TestVectors;

public class CodecTests
{
    private static string? Md5(AV1VideoEncoder codec, byte[] unit)
    {
        VideoSample? s = codec.DecodeVideo(unit, VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1).Cast<VideoSample?>().SingleOrDefault();
        return s == null ? null : Convert.ToHexString(MD5.HashData(s.Value.Sample)).ToLowerInvariant();
    }

    [Theory]
    [MemberData(nameof(DecoderTests.Streams), MemberType = typeof(DecoderTests))]
    public void StreamsDecode(string name)
    {
        (_, _, List<byte[]> units) = Ivf.Read(Path.Combine(DecoderTests.VectorDir, name));
        using var codec = new AV1VideoEncoder();
        List<string> got = units.Select(u => Md5(codec, u)).OfType<string>().ToList();
        List<string> want = DecoderTests.Reference("decode.tsv", name);
        Assert.False(codec.KeyFrameRequired);
        Assert.Equal(want.Count, got.Count);
        if (!name.Contains("444", StringComparison.Ordinal) && !name.Contains("422", StringComparison.Ordinal))   // Those are sampled down.
        {
            Assert.All(want.Zip(got), p => Assert.EndsWith(p.Second, p.First));
        }
        // RGB of the same, which is checked on its own: every shape converts.
        using var rgb = new AV1VideoEncoder();
        Assert.Equal(got.Count, units.Sum(u => rgb.DecodeVideoFaster(u, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1).Count()));
    }

    /// <summary>Without its highest temporal layers, which nothing refers to, the rest of a stream decodes the same.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public void TemporalLayersCanBeDropped(int keep)
    {
        (_, _, List<byte[]> units) = Ivf.Read(Path.Combine(DecoderTests.VectorDir, "l1t3.ivf"));
        List<string> want = DecoderTests.Reference("decode.tsv", "l1t3.ivf");
        using var codec = new AV1VideoEncoder();
        int kept = 0;
        for (int i = 0; i < units.Count; i++)
        {
            if (TemporalId(units[i]) >= keep)
            {
                continue;
            }
            string? got = Md5(codec, units[i]);
            Assert.NotNull(got);
            Assert.EndsWith(got, want[i]);
            Assert.False(codec.KeyFrameRequired);
            kept++;
        }
        Assert.InRange(kept, units.Count * keep / 4, units.Count * keep / 4 + 1);
    }

    /// <summary>The temporal layer of a unit's frame, from the OBU extension header.</summary>
    private static int TemporalId(byte[] unit)
    {
        for (int pos = 0; pos < unit.Length;)
        {
            int type = unit[pos] >> 3 & 15, extension = unit[pos] >> 2 & 1, id = extension != 0 ? unit[pos + 1] >> 5 : 0;
            pos += 1 + extension;
            int size = 0;
            for (int shift = 0; ; shift += 7)
            {
                size |= (unit[pos] & 127) << shift;
                if (unit[pos++] < 128)
                {
                    break;
                }
            }
            if (type is 3 or 6)   // A frame header, or a frame.
            {
                return id;
            }
            pos += size;
        }
        throw new InvalidDataException("no frame");
    }
}
