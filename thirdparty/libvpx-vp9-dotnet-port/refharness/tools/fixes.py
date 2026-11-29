#!/usr/bin/env python3
"""fixes.py - the port's deliberate changes to libvpx's behaviour.

Everything else in the port reproduces libvpx exactly. These few edits change
what the encoder does, or what libvpx's CONFIG_MULTITHREAD 0 build (the
configuration both the reference build and the translation use) gets wrong,
so they are made in the C, once, and both sides get them: the reference build
compiles the fixed copies (refharness/fixes/, which CMakeLists.txt puts in
place of libvpx's files) and the port is translated from a pruned tree with
the same edits. The oracle and the port stay byte-exact with each other; both
differ from upstream libvpx only here.

REFERENCE_FIXES go into the reference build's copies only: they stand in for
what its CONFIG_MULTITHREAD 0 build can't do, running every worker's job in
turn on the calling thread, where the port has real threads.

Usage:
  python fixes.py <libvpx_dir> refharness/fixes   the reference build's copies (FIXES and REFERENCE_FIXES)
  python fixes.py <pruned> <pruned>               in place, before simd.py and the scan (FIXES)
  python fixes.py --files                         the files the reference build's copies are, one a line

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
    # vp9_pickmode.c, find_predictors. vp9_mv_pred picks which of a
    # reference's candidate motion vectors (nearest, near or the partition's
    # predicted one) starts the new motion search (mv_best_ref_index, read by
    # combined_motion_search), but it is skipped for a scaled reference (a
    # resized frame's, or a spatial layer's), and the search starts from
    # whatever the last block to run it left: another block's, another
    # frame's. With row based multithreading that is whichever row the
    # thread's MACROBLOCK last encoded (and the last worker's is cpi->td's,
    # which every worker's is copied from at the next frame), so the frame
    # after a resize came out one of two ways run to run. Reset with the
    # reference's pred_mv_sad, the search starts from the nearest vector;
    # vp9_mv_pred still picks it whenever it runs.
    ('vp9/encoder/vp9_pickmode.c',
     '  x->pred_mv_sad[ref_frame] = INT_MAX;\n'
     '  frame_mv[NEWMV][ref_frame].as_int = INVALID_MV;\n',
     '  x->pred_mv_sad[ref_frame] = INT_MAX;\n'
     '  x->mv_best_ref_index[ref_frame] = 0;\n'
     '  frame_mv[NEWMV][ref_frame].as_int = INVALID_MV;\n'),
    # vp9_encodeframe.c, vp9_init_tile_data, and vp9_multi_thread.c,
    # vp9_row_mt_mem_dealloc. What every threaded build does, which the
    # CONFIG_MULTITHREAD 0 build leaves out: row based multithreading's
    # per-row mode thresholds (row_base_thresh_freq_fact, allocated when
    # adaptive_rd_thresh_row_mt is on: speed 8 and up, layers from 7) are set to
    # NULL for new tiles and freed with the tiles only #if CONFIG_MULTITHREAD.
    # Without the first the reference build finds whatever malloc left there
    # (the port's allocations are zeroed); without the second both leak them.
    ('vp9/encoder/vp9_encodeframe.c',
     '        tile_data->firstpass_top_mv = zero_mv;\n',
     '        tile_data->firstpass_top_mv = zero_mv;\n'
     '        tile_data->row_base_thresh_freq_fact = NULL;\n'),
    ('vp9/encoder/vp9_multi_thread.c',
     '    vp9_row_mt_sync_mem_dealloc(&this_tile->row_mt_sync);\n'
     '  }\n',
     '    vp9_row_mt_sync_mem_dealloc(&this_tile->row_mt_sync);\n'
     '  }\n'
     '\n'
     '  {\n'
     '    int r, c;\n'
     '    for (r = 0; r < multi_thread_ctxt->allocated_tile_rows; r++) {\n'
     '      for (c = 0; c < multi_thread_ctxt->allocated_tile_cols; c++) {\n'
     '        TileDataEnc *t =\n'
     '            &cpi->tile_data[r * multi_thread_ctxt->allocated_tile_cols + c];\n'
     '        if (t->row_base_thresh_freq_fact != NULL) {\n'
     '          vpx_free(t->row_base_thresh_freq_fact);\n'
     '          t->row_base_thresh_freq_fact = NULL;\n'
     '        }\n'
     '      }\n'
     '    }\n'
     '  }\n'),
]

REFERENCE_FIXES = [
    # vp9_thread_common.c, loop_filter_rows_mt. The reference build runs the
    # loop filter's row workers one after another, and its sync_read doesn't
    # wait (CONFIG_MULTITHREAD 0), so with more than one worker a superblock
    # row is filtered before the row above it, reading the edge's unfiltered
    # pixels: the frame differs from libvpx's with threads and from its own
    # with one, and every encode with threads (row_mt or tile columns) drifts
    # from the second inter frame on. One worker filters the rows in order,
    # which is the frame libvpx's threads give. The port filters on real
    # threads, each row waiting on the one above.
    ('vp9/common/vp9_thread_common.c',
     '  const int num_workers = VPXMIN(nworkers, VPXMIN(num_tile_cols, sb_rows));\n',
     '  const int num_workers = 1;\n'
     '  (void)nworkers;\n'
     '  (void)num_tile_cols;\n'),
]


def write_fixed(src_dir, out_dir, fixes):
    for rel in sorted({f[0] for f in fixes}):
        with open(os.path.join(src_dir, rel), encoding='utf-8', newline='') as fh:
            src = fh.read()
        for f_rel, old, new in fixes:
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


def main(argv):
    if argv[1:] == ['--files']:
        for rel in sorted({f[0] for f in FIXES + REFERENCE_FIXES}):
            print(rel)
        return
    if len(argv) != 3:
        raise SystemExit(__doc__)
    src_dir, out_dir = argv[1], argv[2]
    in_place = os.path.normcase(os.path.abspath(src_dir)) == os.path.normcase(os.path.abspath(out_dir))
    write_fixed(src_dir, out_dir, FIXES if in_place else FIXES + REFERENCE_FIXES)


if __name__ == '__main__':
    main(sys.argv)
