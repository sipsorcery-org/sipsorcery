//-----------------------------------------------------------------------------
// Filename: StaleBlockTests.cs
//
// Description: Checks that the encoder codes a block whose two flat areas
// change by equal and opposite amounts. libvpx's realtime CBR mode decision
// skips such a block's residual (the `|| sse == var` shortcut in
// model_rd_for_sb_y_large), leaving the previous frame's pixels; the port
// leaves that shortcut out (refharness/tools/fixes.py).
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
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.VP9.TestVectors;

public class StaleBlockTests
{
    private const int W = 1280, H = 720, CELL = 16, BLACK = 16, WHITE = 235;

    // One pair of cells in each of these 64x64 blocks (block column, block row).
    private static readonly (int bx, int by)[] Blocks =
        { (2, 2), (4, 2), (6, 2), (8, 2), (12, 2), (3, 6), (7, 6), (11, 6), (15, 8), (17, 9) };

    // The pair's cells: side by side, 8x8 aligned, inside the block.
    private static (int x, int y) CellA((int bx, int by) b) => (b.bx * 64 + 16, b.by * 64 + 24);
    private static (int x, int y) CellB((int bx, int by) b) => (b.bx * 64 + 32, b.by * 64 + 24);

    private static byte[] Card(bool flipped)
    {
        int cw = W / 2, ch = H / 2;
        var buf = new byte[W * H + 2 * cw * ch];
        buf.AsSpan().Fill(128);
        foreach (var b in Blocks)
        {
            Fill(buf, CellA(b), flipped ? WHITE : BLACK);
            Fill(buf, CellB(b), flipped ? BLACK : WHITE);
        }
        return buf;
    }

    private static void Fill(byte[] y, (int x, int y) at, int value)
    {
        for (int r = 0; r < CELL; r++)
        {
            y.AsSpan((at.y + r) * W + at.x, CELL).Fill((byte)value);
        }
    }

    private static int Mean(byte[] y, (int x, int y) at)
    {
        int sum = 0;
        for (int r = 0; r < CELL; r++)
        {
            for (int c = 0; c < CELL; c++)
            {
                sum += y[(at.y + r) * W + at.x + c];
            }
        }
        return sum / (CELL * CELL);
    }

    /// <summary>
    /// A still grey picture whose cell pairs swap black and white every few
    /// frames, as a test card's barcode does: every decoded cell must show
    /// the colour it was sent in.
    /// </summary>
    [Fact]
    public void CodesBlocksWhoseChangesCancel()
    {
        const int FRAMES = 90, SWAP_EVERY = 3;
        using var codec = new VP9Codec(targetBitrateKbps: 2000, threads: 1);
        int stale = 0;
        string first = null;
        for (int i = 0; i < FRAMES; i++)
        {
            bool flipped = (i / SWAP_EVERY) % 2 == 1;
            byte[] encoded = codec.EncodeVideo(W, H, Card(flipped), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
            var image = codec.DecodeVideoFaster(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).Single();
            byte[] decoded = new byte[W * H];
            Marshal.Copy(image.Sample, decoded, 0, W * H);
            foreach (var b in Blocks)
            {
                int a = Mean(decoded, CellA(b)), c = Mean(decoded, CellB(b));
                bool ok = flipped ? (a > 128 && c < 128) : (a < 128 && c > 128);
                if (!ok)
                {
                    stale++;
                    first ??= $"frame {i}, block {b}: cells {a} and {c}";
                }
            }
            Thread.Sleep(33);   // VP9Codec times frames by arrival; 30 fps
        }
        Assert.True(stale == 0, $"{stale} stale cell pairs, the first at {first}");
    }
}
