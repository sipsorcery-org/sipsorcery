//-----------------------------------------------------------------------------
// Filename: Content.cs
//
// Description: The synthetic test content of the reference harness
// (thirdparty/libvpx-vp9-dotnet-port/refharness/src/content.c), so the encoder
// tests feed the C# encoder exactly the frames the C encoder was fed: moving
// block texture, a moving square, a gradient and seeded noise, or swapping
// black and white cells on grey, all integer.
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

namespace SIPSorcery.VP9.TestVectors;

internal static unsafe class Content
{
    internal static uint Mix(uint x)
    {
        unchecked
        {
            x ^= x >> 16;
            x *= 0x7feb352dU;
            x ^= x >> 15;
            x *= 0x846ca68bU;
            x ^= x >> 16;
            return x;
        }
    }

    private static int Clamp255(int v) => v < 0 ? 0 : (v > 255 ? 255 : v);

    private static int Texture(uint seed, int p, int tx, int ty, int kind)
    {
        unchecked
        {
            if (kind == 3)
            {
                return 64 + ((tx * 3 + ty * 2) & 127);
            }
            uint blk = Mix(((uint)(tx >> 3) * 73856093U) ^ ((uint)(ty >> 3) * 19349663U) ^
                           (seed + (uint)p * 0x9e3779b9U));
            uint fine = Mix(((uint)tx * 2654435761U) ^ ((uint)ty * 40503U) ^ (seed * 7U + (uint)p));
            return 48 + (int)(blk & 127) + ((tx + ty) & 31) + (int)(fine & 7);
        }
    }

    /// <summary>
    /// cells_frame (kind 4): flat grey, and in every third 64x64 block a black and a white 16x16
    /// cell that swap every 3 frames, with no noise.
    /// </summary>
    private static void Cells(int frame, int w, int h, int ssx, int ssy,
                              byte* y, int ys, byte* u, int us, byte* v, int vs)
    {
        int flip = (frame / 3) & 1;
        for (int r = 0; r < h; ++r)
        {
            for (int c = 0; c < w; ++c)
            {
                int ox = c & 63, oy = r & 63;
                int val = 128;
                if (((c >> 6) + (r >> 6)) % 3 == 0 && oy >= 24 && oy < 40 && ox >= 16 && ox < 48)
                {
                    val = (((ox < 32) ? 1 : 0) ^ flip) != 0 ? 16 : 235;
                }
                y[r * ys + c] = (byte)val;
            }
        }
        for (int r = 0; r < (h + ssy) >> ssy; ++r)
        {
            for (int c = 0; c < (w + ssx) >> ssx; ++c)
            {
                u[r * us + c] = 128;
                v[r * vs + c] = 128;
            }
        }
    }

    /// <summary>content_frame: fills one frame; chroma planes are subsampled by ssx/ssy.</summary>
    internal static void Frame(int kind, uint seed, int frame, int w, int h, int ssx, int ssy,
                               byte* y, int ys, byte* u, int us, byte* v, int vs)
    {
        if (kind == 4)
        {
            Cells(frame, w, h, ssx, ssy, y, ys, u, us, v, vs);
            return;
        }
        unchecked
        {
            int speed = (kind == 2) ? 4 : (kind == 1 ? 0 : 1);
            int scene = kind == 2 ? frame / 24 : 0;
            int panx = frame * 2 * speed;
            int pany = frame * speed;
            for (int p = 0; p < 3; ++p)
            {
                byte* buf = p == 0 ? y : (p == 1 ? u : v);
                int stride = p == 0 ? ys : (p == 1 ? us : vs);
                int sx = p == 0 ? 0 : ssx;
                int sy = p == 0 ? 0 : ssy;
                int pw = (w + sx) >> sx;
                int ph = (h + sy) >> sy;
                int sq = 16 + (w > 64 ? 16 : 0);
                int rangeX = w > sq ? w - sq : 1;
                int rangeY = h > sq ? h - sq : 1;
                int sqx = kind == 1 ? rangeX / 2 : (frame * 5) % rangeX;
                int sqy = kind == 1 ? rangeY / 2 : (frame * 3) % rangeY;
                uint pseed = seed + (uint)scene * 1013U;
                for (int r = 0; r < ph; ++r)
                {
                    for (int c = 0; c < pw; ++c)
                    {
                        int lx = c << sx;
                        int ly = r << sy;
                        int val = Texture(pseed, p, c + (panx >> sx), r + (pany >> sy), kind);
                        if (p == 0)
                        {
                            val += (lx * 32) / (w > 0 ? w : 1);
                        }
                        if (lx >= sqx && lx < sqx + sq && ly >= sqy && ly < sqy + sq)
                        {
                            val = p == 0 ? 220 : (p == 1 ? 90 : 170);
                        }
                        uint n = Mix((uint)lx ^ ((uint)ly << 12) ^ ((uint)frame << 24) ^ (pseed * 31U) ^ (uint)p);
                        val += (int)(n % 5U) - 2;
                        buf[r * stride + c] = (byte)Clamp255(val);
                    }
                }
            }
        }
    }
}
