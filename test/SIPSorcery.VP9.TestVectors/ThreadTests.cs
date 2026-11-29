//-----------------------------------------------------------------------------
// Filename: ThreadTests.cs
//
// Description: The encoder and decoder with threads give the same output as
// with one. Encodes: tile columns encoded on worker threads (row_mt 0), tiles
// written into the bitstream on threads and the loop filter's superblock rows
// filtered on threads, against the same script on one thread (libvpx's
// vp9_ethread_test checks the same). Row based multithreading's encodes
// (superblock rows shared out between the threads, and the bitstream written
// while the loop filter runs when there are threads to spare) on 3, 4 and 8
// threads against 2: libvpx turns adaptive_rd_thresh off with row_mt and
// threads, so one thread differs, but every number above one gives the same
// packets. Decodes: every corpus stream with four threads (tile columns and
// the loop filter's rows on threads) against the reference MD5s. Every worker
// thread is ended with its codec.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 29 Nov 2026  Claude          Row based multithreading on any number of threads.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SIPSorcery.VP9.TestVectors;

public unsafe class ThreadTests
{
    // Script lines (refharness/scripts/encode.txt keys) with tile columns, so
    // the threads have tiles to share.
    private static readonly string[] s_scripts =
    {
        "mt-hd cpu=7 w=1280 h=720 tcols=2 kbps=1500 frames=20 kind=2",
        "mt-vga cpu=7 w=640 h=360 tcols=1 kbps=700 frames=10",
        "mt-s5 cpu=5 w=1280 h=720 tcols=2 kbps=1500 frames=8 kind=2",
        "mt-s9 cpu=9 w=1280 h=720 tcols=2 kbps=1200 frames=12 kind=3",
        "mt-resize cpu=7 w=1280 h=720 tcols=2 kbps=1200 frames=12 ev=size@4=640x360,size@8=1280x720",
        "mt-l3t3 cpu=7 ss=3 ts=3 w=1280 h=720 tcols=2 kbps=1500 frames=12",
        "mt-1080 cpu=8 w=1920 h=1080 tcols=2 kbps=3000 frames=6 kind=2",
    };

    public static IEnumerable<object[]> Encodes() =>
        from line in s_scripts
        from threads in new[] { 2, 3, 4 }
        select new object[] { line, threads };

    // Row based multithreading, with tile columns too and without, a resize
    // (scaled references) and spatial layers.
    private static readonly string[] s_rowMtScripts =
    {
        "rowmt-hd cpu=7 w=1280 h=720 tcols=2 rowmt=1 kbps=1500 frames=20 kind=2",
        "rowmt-vga cpu=7 w=640 h=360 rowmt=1 kbps=700 frames=10",
        "rowmt-s9 cpu=9 w=1280 h=720 tcols=2 rowmt=1 kbps=1200 frames=12 kind=3",
        "rowmt-resize cpu=7 w=1280 h=720 tcols=2 rowmt=1 kbps=1200 frames=12 ev=size@4=640x360,size@8=1280x720",
        "rowmt-l3t3 cpu=7 ss=3 ts=3 w=1280 h=720 tcols=2 rowmt=1 kbps=1500 frames=12",
    };

    public static IEnumerable<object[]> RowMtEncodes() =>
        from line in s_rowMtScripts
        from threads in new[] { 3, 4, 8 }
        select new object[] { line, threads };

    [Theory]
    [MemberData(nameof(RowMtEncodes))]
    public void RowMtEncodeMatchesTwoThreads(string line, int threads)
    {
        long liveBefore = vpx_mem.vpx_mem_live_allocations;
        int threadsBefore = worker_threads.live_threads;
        var expected = EncodeScript.Run(line + " threads=2", out string name);
        var actual = EncodeScript.Run(line + " threads=" + threads, out _);
        for (int i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            Assert.True(expected[i].Row == actual[i].Row,
                string.Format("{0} with {1} threads, packet {2}: expected {3}, got {4}", name, threads, i, expected[i].Row, actual[i].Row));
        }
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(liveBefore, vpx_mem.vpx_mem_live_allocations);
        Assert.Equal(threadsBefore, worker_threads.live_threads);
    }

    [Theory]
    [MemberData(nameof(Encodes))]
    public void EncodeMatchesOneThread(string line, int threads)
    {
        long liveBefore = vpx_mem.vpx_mem_live_allocations;
        int threadsBefore = worker_threads.live_threads;
        var expected = EncodeScript.Run(line, out string name);
        var actual = EncodeScript.Run(line + " threads=" + threads, out _);
        for (int i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            Assert.True(expected[i].Row == actual[i].Row,
                string.Format("{0} with {1} threads, packet {2}: expected {3}, got {4}", name, threads, i, expected[i].Row, actual[i].Row));
        }
        Assert.Equal(expected.Count, actual.Count);

        // The tiles decoded on threads give the frames one thread does.
        var oneThread = DecodePackets(actual, 1);
        var threaded = DecodePackets(actual, (uint)threads);
        Assert.Equal(actual.Count, oneThread.Count);
        Assert.Equal(oneThread, threaded);
        Assert.Equal(liveBefore, vpx_mem.vpx_mem_live_allocations);
        Assert.Equal(threadsBefore, worker_threads.live_threads);
    }

    /// <summary>The MD5 of each frame the packets decode to.</summary>
    private static List<string> DecodePackets(List<EncodedPacket> packets, uint threads)
    {
        var md5s = new List<string>();
        vpx_codec_ctx_t codec = default;
        vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = threads };
        Assert.Equal(0, (int)vpx_decoder.vpx_codec_dec_init_ver(&codec, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, vpx_decoder.VPX_DECODER_ABI_VERSION));
        try
        {
            foreach (var pkt in packets)
            {
                fixed (byte* p = pkt.Data)
                {
                    Assert.Equal(0, (int)vpx_decoder.vpx_codec_decode(&codec, p, (uint)pkt.Data.Length, null, 0));
                }
                void* iter = null;
                vpx_image_t* img;
                while ((img = vpx_decoder.vpx_codec_get_frame(&codec, &iter)) != null)
                {
                    md5s.Add(DecoderCorpusTests.ImageMd5(img));
                }
            }
        }
        finally
        {
            vpx_codec.vpx_codec_destroy(&codec);
        }
        return md5s;
    }

    [Theory]
    [MemberData(nameof(DecoderCorpusTests.Streams), MemberType = typeof(DecoderCorpusTests))]
    public void DecodeMatchesReference(string name)
    {
        long liveBefore = vpx_mem.vpx_mem_live_allocations;
        int threadsBefore = worker_threads.live_threads;
        var expected = DecoderCorpusTests.Reference()[name];
        var actual = DecoderCorpusTests.Decode(name, 4);
        for (int i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            Assert.True(expected[i] == actual[i], string.Format("{0} row {1} (4 threads): expected {2}, got {3} ({4})",
                name, i, expected[i], actual[i], DecoderCorpusTests.LastErrorDetail));
        }
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(liveBefore, vpx_mem.vpx_mem_live_allocations);
        Assert.Equal(threadsBefore, worker_threads.live_threads);
    }
}
