/* See content.h. Mirrored in C# by test/SIPSorcery.VP9.TestVectors/Content.cs. */
#include "content.h"

uint32_t content_mix(uint32_t x) {
  x ^= x >> 16;
  x *= 0x7feb352dU;
  x ^= x >> 15;
  x *= 0x846ca68bU;
  x ^= x >> 16;
  return x;
}

static int clamp255(int v) { return v < 0 ? 0 : (v > 255 ? 255 : v); }

/* Texture value at absolute texture coordinates (tx, ty) for plane p. */
static int texture(uint32_t seed, int p, int tx, int ty, int kind) {
  int v;
  if (kind == 3) {
    v = 64 + ((tx * 3 + ty * 2) & 127);
  } else {
    const uint32_t blk = content_mix(((uint32_t)(tx >> 3) * 73856093U) ^
                                     ((uint32_t)(ty >> 3) * 19349663U) ^
                                     (seed + (uint32_t)p * 0x9e3779b9U));
    const uint32_t fine = content_mix(((uint32_t)tx * 2654435761U) ^ ((uint32_t)ty * 40503U) ^
                                      (seed * 7U + (uint32_t)p));
    v = 48 + (int)(blk & 127) + ((tx + ty) & 31) + (int)(fine & 7);
  }
  return v;
}

/* kind 4: see content.h. */
static void cells_frame(int frame, int w, int h, int ssx, int ssy, uint8_t *y, int ys,
                        uint8_t *u, int us, uint8_t *v, int vs) {
  const int flip = (frame / 3) & 1;
  int r, c;
  for (r = 0; r < h; ++r) {
    for (c = 0; c < w; ++c) {
      const int ox = c & 63, oy = r & 63;
      int val = 128;
      if (((c >> 6) + (r >> 6)) % 3 == 0 && oy >= 24 && oy < 40 && ox >= 16 && ox < 48) {
        val = ((ox < 32) ^ flip) ? 16 : 235;
      }
      y[r * ys + c] = (uint8_t)val;
    }
  }
  for (r = 0; r < (h + ssy) >> ssy; ++r) {
    for (c = 0; c < (w + ssx) >> ssx; ++c) {
      u[r * us + c] = 128;
      v[r * vs + c] = 128;
    }
  }
}

void content_frame(int kind, uint32_t seed, int frame, int w, int h, int ssx, int ssy,
                   uint8_t *y, int ys, uint8_t *u, int us, uint8_t *v, int vs) {
  int p;
  if (kind == 4) {
    cells_frame(frame, w, h, ssx, ssy, y, ys, u, us, v, vs);
    return;
  }
  int panx, pany, speed;
  int scene = 0;
  speed = (kind == 2) ? 4 : (kind == 1 ? 0 : 1);
  if (kind == 2) scene = frame / 24;
  panx = frame * 2 * speed;
  pany = frame * speed;
  for (p = 0; p < 3; ++p) {
    uint8_t *buf = p == 0 ? y : (p == 1 ? u : v);
    const int stride = p == 0 ? ys : (p == 1 ? us : vs);
    const int sx = p == 0 ? 0 : ssx;
    const int sy = p == 0 ? 0 : ssy;
    const int pw = (w + sx) >> sx;
    const int ph = (h + sy) >> sy;
    /* Moving square in luma coordinates. */
    const int sq = 16 + (w > 64 ? 16 : 0);
    const int range_x = w > sq ? w - sq : 1;
    const int range_y = h > sq ? h - sq : 1;
    const int sqx = kind == 1 ? range_x / 2 : (frame * 5) % range_x;
    const int sqy = kind == 1 ? range_y / 2 : (frame * 3) % range_y;
    const uint32_t pseed = seed + (uint32_t)scene * 1013U;
    int r, c;
    for (r = 0; r < ph; ++r) {
      for (c = 0; c < pw; ++c) {
        const int lx = c << sx;
        const int ly = r << sy;
        int val = texture(pseed, p, c + (panx >> sx), r + (pany >> sy), kind);
        if (p == 0) val += (lx * 32) / (w > 0 ? w : 1);
        if (lx >= sqx && lx < sqx + sq && ly >= sqy && ly < sqy + sq) {
          val = p == 0 ? 220 : (p == 1 ? 90 : 170);
        }
        {
          const uint32_t n = content_mix((uint32_t)lx ^ ((uint32_t)ly << 12) ^
                                         ((uint32_t)frame << 24) ^ (pseed * 31U) ^
                                         (uint32_t)p);
          val += (int)(n % 5U) - 2;
        }
        buf[r * stride + c] = (uint8_t)clamp255(val);
      }
    }
  }
}
