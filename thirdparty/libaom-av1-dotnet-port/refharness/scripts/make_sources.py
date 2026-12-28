#!/usr/bin/env python3
"""make_sources.py <out dir> - the synthetic clips (y4m) make_streams.sh encodes. Deterministic."""
import os
import sys

import numpy as np


def texture(rng, n=512):
    """A smooth random field with detail at several scales, 0..1, wrapping at its edges."""
    f = np.zeros((n, n))
    for s, a in ((4, 1.0), (8, .7), (16, .5), (32, .4), (64, .3), (128, .2)):
        g = rng.random((s, s))
        t = np.arange(n) * s / n
        i, r = t.astype(int), t % 1
        r = r * r * (3 - 2 * r)
        g = g[i] * (1 - r)[:, None] + g[(i + 1) % s] * r[:, None]
        f += a * (g[:, i] * (1 - r) + g[:, (i + 1) % s] * r)
    return (f - f.min()) / (f.max() - f.min())


def sample(tex, x, y):
    n = tex.shape[0]
    xi, yi = np.floor(x).astype(int), np.floor(y).astype(int)
    fx, fy = x - xi, y - yi
    a, b = tex[yi % n, xi % n], tex[yi % n, (xi + 1) % n]
    c, d = tex[(yi + 1) % n, xi % n], tex[(yi + 1) % n, (xi + 1) % n]
    return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy


def natural(w, h, n, seed=1, zoom=0.01, turn=0.012, fade=False, cut=None):
    """A turning, zooming background with objects that slide, turn and flash over it."""
    rng = np.random.default_rng(seed)
    tex = [texture(rng) for _ in range(4)]
    objs = [(rng.random() * w, rng.random() * h, rng.random() * 6 - 3, rng.random() * 4 - 2,
             8 + rng.random() * w / 5, k % 3) for k in range(5)]
    yy, xx = np.mgrid[0:h, 0:w].astype(float)
    for t in range(n):
        off = 200 if cut is not None and t >= cut else 0
        z, a = 1 + zoom * t, turn * t
        u = ((xx - w / 2) * np.cos(a) - (yy - h / 2) * np.sin(a)) * z + 256 + off
        v = ((xx - w / 2) * np.sin(a) + (yy - h / 2) * np.cos(a)) * z + 256 + off
        Y = 30 + 190 * sample(tex[0], u, v)
        U = 80 + 90 * sample(tex[1], u, v)
        V = 80 + 90 * sample(tex[2], u, v)
        for ox, oy, vx, vy, r, kind in objs:
            cx, cy = ox + vx * t, oy + vy * t
            if kind == 0:
                m = (xx - cx) ** 2 + (yy - cy) ** 2 < r * r
            elif kind == 1:
                m = (abs(xx - cx) < r) & (abs(yy - cy) < r * .6)
            else:
                m = abs(xx - cx) + abs(yy - cy) < r
            s = sample(tex[3], xx - cx + 90 * kind, (yy - cy) * (1 + .02 * t))
            Y = np.where(m, 20 + 220 * s, Y)
            U = np.where(m, 60 + 50 * kind, U)
            V = np.where(m, 190 - 50 * kind, V)
        if fade:
            Y = Y * (1 - .06 * t)
        Y = Y + rng.normal(0, 1.5, Y.shape)
        yield [np.clip(np.rint(p), 0, 255).astype(np.uint8) for p in (Y, U, V)]


def screen(w, h, n, seed=2):
    """Text-like glyphs in a few flat colours, scrolling, with a window that moves over it."""
    rng = np.random.default_rng(seed)
    glyphs = rng.random((24, 7, 5)) < .5
    H = h * 2
    page = [np.full((H, w), c, np.uint8) for c in (245, 128, 128)]
    for row in range(0, H - 8, 11):
        ink = [(20, 128, 128), (90, 90, 200), (150, 170, 100)][int(rng.integers(3))]
        for col in range(4, w - 8, 7):
            if rng.random() < .18:
                continue
            g = glyphs[int(rng.integers(24))]
            for p, c in zip(page, ink):
                p[row:row + 7, col:col + 5][g] = c
    for t in range(n):
        s = (t // 2) * 3
        f = [p[s:s + h].copy() for p in page]
        x, y = 10 + 5 * t, 14 + 2 * t
        for p, c, b in zip(f, (60, 160, 110), (200, 100, 140)):
            p[y:y + 40, x:x + 60] = c
            p[y:y + 8, x:x + 60] = b
        yield f


def write(path, w, h, frames, fmt='420jpeg'):
    with open(path, 'wb') as f:
        f.write(b'YUV4MPEG2 W%d H%d F30:1 Ip A1:1 C%s\n' % (w, h, fmt.encode()))
        for y, u, v in frames:
            f.write(b'FRAME\n')
            f.write(y.tobytes())
            for p in (u, v):
                if fmt != '444':
                    p = p[:, ::2]
                    if fmt == '420jpeg':
                        p = p[::2]
                f.write(p.tobytes())


def main():
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)

    def clip(name, w, h, frames, fmt='420jpeg'):
        write(os.path.join(out, name + '.y4m'), w, h, frames, fmt)

    clip('nat', 176, 144, natural(176, 144, 20))
    clip('natb', 320, 192, natural(320, 192, 16, seed=3))
    clip('big', 640, 384, natural(640, 384, 8, seed=4))
    clip('fade', 176, 144, natural(176, 144, 12, seed=5, fade=True))
    clip('cut', 176, 144, natural(176, 144, 20, seed=6, cut=9))
    clip('scr', 208, 160, screen(208, 160, 12))
    clip('nat444', 128, 96, natural(128, 96, 10, seed=7), '444')
    clip('scr444', 128, 96, screen(128, 96, 8), '444')
    clip('nat422', 128, 96, natural(128, 96, 8, seed=8), '422')
    for w, h in ((1, 1), (2, 2), (3, 5), (8, 8), (10, 66), (66, 10), (17, 33), (64, 64), (65, 130), (99, 101), (130, 65)):
        clip('s%dx%d' % (w, h), w, h, natural(w, h, 8, seed=w * 131 + h))


main()
