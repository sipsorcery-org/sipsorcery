//-----------------------------------------------------------------------------
// Filename: DecoderTests.cs
//
// Description: Decodes the test streams with the port and compares the
// MD5 of each frame with the C decoder's (reference/decode.tsv).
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
using Xunit;

namespace SIPSorcery.AV1.TestVectors;

public unsafe class DecoderTests
{
    internal static readonly string VectorDir = Path.Combine(AppContext.BaseDirectory, "TestVectors");

    public static IEnumerable<object[]> Streams() =>
        Directory.GetFiles(VectorDir, "*.ivf").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).Select(n => new object[] { n });

    /// <summary>The rows of a reference file by their first column, the stream's name.</summary>
    internal static List<string> Reference(string file, string name) =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, file))
            .Where(l => l.StartsWith(name + "\t", StringComparison.Ordinal))
            .Select(l => l.Substring(name.Length + 1))
            .ToList();

    internal static string ImageMd5(aom_image_t* img)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        for (int plane = 0; plane < 3; plane++)
        {
            int w = (int)(plane == 0 ? img->d_w : (img->d_w + img->x_chroma_shift) >> (int)img->x_chroma_shift);
            int h = (int)(plane == 0 ? img->d_h : (img->d_h + img->y_chroma_shift) >> (int)img->y_chroma_shift);
            for (int y = 0; y < h; y++)
            {
                md5.AppendData(new ReadOnlySpan<byte>(img->planes[plane] + y * img->stride[plane], w));
            }
        }
        return Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
    }

    internal static aom_codec_ctx_t NewDecoder(int threads = 1)
    {
        aom_codec_ctx_t codec = default;
        aom_codec_dec_cfg_t cfg = new aom_codec_dec_cfg_t { threads = (uint)threads, allow_lowbitdepth = 1 };
        Assert.Equal(0, aom_decoder.aom_codec_dec_init_ver(&codec, av1_dx_iface.aom_codec_av1_dx(), &cfg, 0, aom_decoder.AOM_DECODER_ABI_VERSION));
        return codec;
    }

    [Theory]
    [MemberData(nameof(Streams))]
    public void FramesMatchReference(string name) => Decode(name, 1, true);

    /// <summary>Decoded by several threads, by rows within tiles and by tiles alone, the frames are the same.</summary>
    [Theory]
    [MemberData(nameof(Streams))]
    public void ThreadsMatchReference(string name)
    {
        Decode(name, 2, true);
        Decode(name, 4, false);
        Decode(name, 8, true);
    }

    private static void Decode(string name, int threads, bool rows)
    {
        long liveBefore = aom_mem.aom_mem_live_allocations;
        var expected = Reference("decode.tsv", name);
        Assert.NotEmpty(expected);
        var frames = Ivf.Read(Path.Combine(VectorDir, name)).Frames;
        aom_codec_ctx_t codec = NewDecoder(threads);
        aom_codec.aom_codec_control(&codec, aomdx.AV1D_SET_ROW_MT, rows ? 1 : 0);
        int row = 0, shown = 0;
        try
        {
            for (int i = 0; i < frames.Count; i++)
            {
                fixed (byte* p = frames[i])
                {
                    int err = aom_decoder.aom_codec_decode(&codec, p, (nuint)frames[i].Length, null);
                    Assert.True(err == 0, $"{name} packet {i}: error {err}: {Tab.ToStr(aom_codec.aom_codec_error_detail(&codec))}");
                }
                void* iter = null;
                aom_image_t* img;
                while ((img = aom_decoder.aom_codec_get_frame(&codec, &iter)) != null)
                {
                    string actual = $"{i}\t{shown++}\t{img->d_w}\t{img->d_h}\t{ImageMd5(img)}";
                    Assert.True(expected[row] == actual, $"{name} threads {threads} row {row}: expected {expected[row]}, got {actual}");
                    row++;
                }
            }
        }
        finally
        {
            aom_codec.aom_codec_destroy(&codec);
        }
        Assert.Equal(expected.Count, row);
        Assert.Equal(liveBefore, aom_mem.aom_mem_live_allocations);
    }
}
