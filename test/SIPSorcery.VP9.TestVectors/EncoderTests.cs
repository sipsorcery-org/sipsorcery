//-----------------------------------------------------------------------------
// Filename: EncoderTests.cs
//
// Description: Runs every encoder script (refharness/scripts/encode.txt)
// through the ported encoder and checks each output packet (index, frame,
// pts, size, flags and MD5 of the bytes) against the C-only realtime
// reference build's (vp9ref encode, reference/encode.tsv). Every packet is
// then decoded with the ported decoder.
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
using Xunit;

namespace SIPSorcery.VP9.TestVectors;

public unsafe class EncoderTests
{
    private static readonly string Dir = AppContext.BaseDirectory;

    private static IEnumerable<string> ScriptLines() =>
        File.ReadAllLines(Path.Combine(Dir, "encode.txt"))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l[0] != '#');

    public static IEnumerable<object[]> Scripts() =>
        ScriptLines().Select(l => new object[] { l.Split(' ', '\t')[0] });

    /// <summary>The reference rows of one script: "packet\tframe\tpts\tsize\tflags\tmd5".</summary>
    private static List<string> Reference(string name) =>
        File.ReadAllLines(Path.Combine(Dir, "encode.tsv"))
            .Where(l => l.StartsWith(name + "\t", StringComparison.Ordinal))
            .Select(l => l.Substring(name.Length + 1))
            .ToList();

    internal static List<EncodedPacket> Encode(string name)
    {
        string line = ScriptLines().Single(l => l.Split(' ', '\t')[0] == name);
        return EncodeScript.Run(line, out _);
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void PacketsMatchReference(string name)
    {
        long liveBefore = vpx_mem.vpx_mem_live_allocations;
        var expected = Reference(name);
        Assert.NotEmpty(expected);
        Assert.DoesNotContain("FAILED", expected);
        var packets = Encode(name);
        for (int i = 0; i < Math.Min(expected.Count, packets.Count); i++)
        {
            Assert.True(expected[i] == packets[i].Row, string.Format("{0} packet {1}: expected {2}, got {3}", name, i, expected[i], packets[i].Row));
        }
        Assert.Equal(expected.Count, packets.Count);
        Assert.Equal(liveBefore, vpx_mem.vpx_mem_live_allocations);
    }

    /// <summary>Every packet the encoder writes decodes with the ported decoder, one shown frame each.</summary>
    [Theory]
    [MemberData(nameof(Scripts))]
    public void PacketsDecode(string name)
    {
        var packets = Encode(name);
        long liveBefore = vpx_mem.vpx_mem_live_allocations;
        vpx_codec_ctx_t codec = default;
        vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = 1 };
        Assert.Equal(0, (int)vpx_decoder.vpx_codec_dec_init_ver(&codec, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, vpx_decoder.VPX_DECODER_ABI_VERSION));
        try
        {
            foreach (var pkt in packets)
            {
                fixed (byte* p = pkt.Data)
                {
                    int err = (int)vpx_decoder.vpx_codec_decode(&codec, p, (uint)pkt.Data.Length, null, 0);
                    Assert.True(err == 0, string.Format("{0} packet {1}: decode error {2}: {3}", name, pkt.Index, err, Tab.ToStr(vpx_codec.vpx_codec_error_detail(&codec))));
                }
                void* iter = null;
                int shown = 0;
                while (vpx_decoder.vpx_codec_get_frame(&codec, &iter) != null)
                {
                    shown++;
                }
                Assert.True(shown == 1, string.Format("{0} packet {1}: {2} frames shown", name, pkt.Index, shown));
            }
        }
        finally
        {
            vpx_codec.vpx_codec_destroy(&codec);
        }
        Assert.Equal(liveBefore, vpx_mem.vpx_mem_live_allocations);
    }
}
