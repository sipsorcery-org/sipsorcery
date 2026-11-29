//-----------------------------------------------------------------------------
// Filename: DecoderCorpusTests.cs
//
// Description: Decodes every stream of the corpus through the ported libvpx
// decoder API (vpx_codec_dec_init / vpx_codec_decode / vpx_codec_get_frame)
// and checks each output frame's MD5 against the C-only reference build's
// (vp9ref decode, reference/decode.tsv). Mirrors decode_file in
// refharness/src/vp9ref.c.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace SIPSorcery.VP9.TestVectors;

public unsafe class DecoderCorpusTests
{
    private static readonly string Dir = AppContext.BaseDirectory;

    /// <summary>The reference rows of one stream: "packet\tframe\tw\th\tmd5" or "packet\terr\tcode".</summary>
    internal static Dictionary<string, List<string>> Reference()
    {
        var d = new Dictionary<string, List<string>>();
        foreach (string line in File.ReadAllLines(Path.Combine(Dir, "decode.tsv")))
        {
            if (line.Length == 0)
            {
                continue;
            }
            int tab = line.IndexOf('\t');
            string name = line.Substring(0, tab);
            if (!d.TryGetValue(name, out var rows))
            {
                d[name] = rows = new List<string>();
            }
            rows.Add(line.Substring(tab + 1));
        }
        return d;
    }

    public static IEnumerable<object[]> Streams() =>
        Directory.GetFiles(Path.Combine(Dir, "TestVectors"), "*.ivf").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).Select(n => new object[] { n });

    /// <summary>MD5 of the visible planes, row by row (vp9ref.c image_md5).</summary>
    internal static string ImageMd5(vpx_image_t* img)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        for (int plane = 0; plane < 3; plane++)
        {
            byte* buf = img->planes[plane];
            int w = plane != 0 ? (int)((img->d_w + img->x_chroma_shift) >> (int)img->x_chroma_shift) : (int)img->d_w;
            int h = plane != 0 ? (int)((img->d_h + img->y_chroma_shift) >> (int)img->y_chroma_shift) : (int)img->d_h;
            for (int y = 0; y < h; y++)
            {
                md5.AppendData(new ReadOnlySpan<byte>(buf, w));
                buf += img->stride[plane];
            }
        }
        return Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>vpx_codec_error_detail after the last failed decode, for failure messages.</summary>
    [ThreadStatic]
    internal static string LastErrorDetail;

    /// <summary>Decodes a stream with the ported API, returning rows in the reference format.</summary>
    internal static List<string> Decode(string name, uint threads = 1)
    {
        var (_, _, frames) = Ivf.Read(Path.Combine(Dir, "TestVectors", name));
        var rows = new List<string>();
        vpx_codec_ctx_t codec = default;
        vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = threads };
        int res = (int)vpx_decoder.vpx_codec_dec_init_ver(&codec, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, vpx_decoder.VPX_DECODER_ABI_VERSION);
        Assert.Equal(0, res);
        int frame = 0;
        try
        {
            for (int packet = 0; packet < frames.Count; packet++)
            {
                fixed (byte* p = frames[packet])
                {
                    int err = (int)vpx_decoder.vpx_codec_decode(&codec, p, (uint)frames[packet].Length, null, 0);
                    if (err != 0)
                    {
                        rows.Add(string.Format("{0}\terr\t{1}", packet, err));
                        LastErrorDetail = Tab.ToStr(vpx_codec.vpx_codec_error_detail(&codec));
                    }
                }
                void* iter = null;   // vpx_codec_iter_t
                vpx_image_t* img;
                while ((img = vpx_decoder.vpx_codec_get_frame(&codec, &iter)) != null)
                {
                    rows.Add(string.Format("{0}\t{1}\t{2}\t{3}\t{4}", packet, frame, img->d_w, img->d_h, ImageMd5(img)));
                    frame++;
                }
            }
        }
        finally
        {
            vpx_codec.vpx_codec_destroy(&codec);
        }
        return rows;
    }

    [Theory]
    [MemberData(nameof(Streams))]
    public void FramesMatchReference(string name)
    {
        long liveBefore = vpx_mem.vpx_mem_live_allocations;
        var expected = Reference()[name];
        var actual = Decode(name);
        for (int i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            Assert.True(expected[i] == actual[i], string.Format("{0} row {1}: expected {2}, got {3} ({4})", name, i, expected[i], actual[i], LastErrorDetail));
        }
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(liveBefore, vpx_mem.vpx_mem_live_allocations);
    }
}
