#!/usr/bin/env python3
"""fixes.py - the port's deliberate changes to libvpx's behaviour.

Everything else in the port reproduces libvpx exactly. These few edits change
what the encoder does, so they are made in the C, once, and both sides get
them: the reference build compiles the fixed copies (refharness/fixes/, which
CMakeLists.txt puts in place of libvpx's files) and the port is translated from
a pruned tree with the same edits. The oracle and the port stay byte-exact
with each other; both differ from upstream libvpx only here.

Usage:
  python fixes.py <libvpx_dir> refharness/fixes   the reference build's copies
  python fixes.py <pruned> <pruned>               in place, before simd.py and the scan
  python fixes.py --files                         the files it changes, one a line

Each fix says what it changes and why.
"""
import os
import sys

FIXES = [
    # vp9_pickmode.c, model_rd_for_sb_y_large (CBR, blocks of 32x32 and up at
    # speed 7 and above). The skip test takes a transform block's DC as
    # quantised to zero when it is under dc_thr, OR when the residual over the
    # whole partition block sums to nearly nothing (sse == var, i.e. the
    # block's sum squared over its pixel count rounds to 0). Two flat areas in
    # one block changing by equal and opposite amounts (a barcode's cells
    # swapping black and white) make that true while each 8x8 block holds
    # nothing but DC: every 8x8's AC test passes too, the block is coded as
    # skipped, and it keeps the previous frame's pixels. The per-transform-
    # block test alone is what the DC test means; libaom has the same
    # shortcut. Without it these blocks are coded, at the same bitrate and
    # speed (benchmarks/TranscodeLoop/README.md, "vp9.net's stale blocks";
    # test/SIPSorcery.VP9.TestVectors/StaleBlockTests.cs).
    ('vp9/encoder/vp9_pickmode.c',
     '      if (!(sse_tx[k] - var_tx[k] < dc_thr || sse == var)) {\n',
     '      if (!(sse_tx[k] - var_tx[k] < dc_thr)) {\n'),
]


def main(argv):
    if argv[1:] == ['--files']:
        for rel in sorted({f[0] for f in FIXES}):
            print(rel)
        return
    if len(argv) != 3:
        raise SystemExit(__doc__)
    src_dir, out_dir = argv[1], argv[2]
    for rel in sorted({f[0] for f in FIXES}):
        with open(os.path.join(src_dir, rel), encoding='utf-8', newline='') as fh:
            src = fh.read()
        for f_rel, old, new in FIXES:
            if f_rel != rel:
                continue
            if src.count(old) != 1:
                raise SystemExit('fix not found once in %s: %r' % (rel, old[:80]))
            src = src.replace(old, new)
        dst = os.path.join(out_dir, rel)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        with open(dst, 'w', encoding='utf-8', newline='') as fh:
            fh.write(src)
        print('fixed', dst)


if __name__ == '__main__':
    main(sys.argv)
