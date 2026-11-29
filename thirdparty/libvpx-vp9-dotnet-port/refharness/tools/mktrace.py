#!/usr/bin/env python3
"""mktrace.py - writes the instrumented libvpx sources for the vp9trace driver
into refharness/trace/ (run from refharness/; LIBVPX defaults to C:\\dev\\libvpx).

vp9trace decodes a stream with a copy of the C decoder that logs, to the file
vp9_trace_file points at:
  - every bool decoder read  "r <prob> <bit>"
  - every decode_block       "b <mi_row> <mi_col> <bsize>"
  - every frame start        "f <n>"
SIPSorcery.VP9 writes the same lines under its DEBUG-TRACE hooks, so the first
differing line pins the first divergence.
"""
import os
import sys

V = sys.argv[1] if len(sys.argv) > 1 else r'C:\dev\libvpx'
OUT = 'trace'


def patch(rel, edits):
    src = open(os.path.join(V, rel), encoding='utf-8').read()
    for old, new in edits:
        if old not in src:
            raise SystemExit('pattern not found in %s: %r' % (rel, old[:60]))
        src = src.replace(old, new, 1)
    dst = os.path.join(OUT, rel)
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    open(dst, 'w', encoding='utf-8', newline='\n').write(src)


HOOK_DECL = '''#include <stdio.h>
extern FILE *vp9_trace_file;
'''

patch('vpx_dsp/bitreader.h', [
    ('#include <stddef.h>\n', '#include <stddef.h>\n' + HOOK_DECL),
    ('''  r->value = value;
  r->count = count;
  r->range = range;

#if CONFIG_BITSTREAM_DEBUG''', '''  r->value = value;
  r->count = count;
  r->range = range;
  if (vp9_trace_file) fprintf(vp9_trace_file, "r %d %u\\n", prob, bit);

#if CONFIG_BITSTREAM_DEBUG'''),
])

FC_TRACE = '''#include <stddef.h>
/* "fc <tag> h..": a hash of each FRAME_CONTEXT field, to find where the
   probabilities part. */
static void vp9_trace_fc(const char *tag, const FRAME_CONTEXT *fc) {
  static const size_t off[] = {
    offsetof(FRAME_CONTEXT, y_mode_prob), offsetof(FRAME_CONTEXT, uv_mode_prob),
    offsetof(FRAME_CONTEXT, partition_prob), offsetof(FRAME_CONTEXT, coef_probs),
    offsetof(FRAME_CONTEXT, switchable_interp_prob), offsetof(FRAME_CONTEXT, inter_mode_probs),
    offsetof(FRAME_CONTEXT, intra_inter_prob), offsetof(FRAME_CONTEXT, comp_inter_prob),
    offsetof(FRAME_CONTEXT, single_ref_prob), offsetof(FRAME_CONTEXT, comp_ref_prob),
    offsetof(FRAME_CONTEXT, tx_probs), offsetof(FRAME_CONTEXT, skip_probs),
    offsetof(FRAME_CONTEXT, nmvc), offsetof(FRAME_CONTEXT, initialized)
  };
  const unsigned char *p = (const unsigned char *)fc;
  int k;
  size_t i;
  if (!vp9_trace_file) return;
  fprintf(vp9_trace_file, "fc %s", tag);
  for (k = 0; k + 1 < (int)(sizeof(off) / sizeof(off[0])); ++k) {
    unsigned int h = 0;
    for (i = off[k]; i < off[k + 1]; ++i) h = h * 31u + p[i];
    fprintf(vp9_trace_file, " %u", h);
  }
  fprintf(vp9_trace_file, "\\n");
}

void vp9_decode_frame(VP9Decoder *pbi, const uint8_t *data,'''

patch('vp9/decoder/vp9_decodeframe.c', [
    ('''  vpx_reader *r = &twd->bit_reader;
  MACROBLOCKD *const xd = &twd->xd;
''', '''  vpx_reader *r = &twd->bit_reader;
  MACROBLOCKD *const xd = &twd->xd;
  if (vp9_trace_file) fprintf(vp9_trace_file, "b %d %d %d\\n", mi_row, mi_col, (int)bsize);
'''),
    ('void vp9_decode_frame(VP9Decoder *pbi, const uint8_t *data,', FC_TRACE),
    ('''  *cm->fc = cm->frame_contexts[cm->frame_context_idx];
''', '''  *cm->fc = cm->frame_contexts[cm->frame_context_idx];
  vp9_trace_fc("load", cm->fc);
'''),
    ('''  new_fb->corrupted = read_compressed_header(pbi, data, first_partition_size);
''', '''  new_fb->corrupted = read_compressed_header(pbi, data, first_partition_size);
  vp9_trace_fc("hdr", cm->fc);
'''),
    ('''  if (cm->refresh_frame_context && !context_updated)
    cm->frame_contexts[cm->frame_context_idx] = *cm->fc;
}''', '''  if (cm->refresh_frame_context && !context_updated)
    cm->frame_contexts[cm->frame_context_idx] = *cm->fc;
  vp9_trace_fc("end", cm->fc);
}'''),
])
patch('vp9/decoder/vp9_detokenize.c', [
    ('static INLINE int read_bool(vpx_reader *r, int prob, BD_VALUE *value,',
     'static INLINE int read_bool_(vpx_reader *r, int prob, BD_VALUE *value,'),
    ('static INLINE int read_coeff(vpx_reader *r, const vpx_prob *probs, int n,',
     '''static INLINE int read_bool(vpx_reader *r, int prob, BD_VALUE *value,
                            int *count, unsigned int *range) {
  const int bit = read_bool_(r, prob, value, count, range);
  if (vp9_trace_file) fprintf(vp9_trace_file, "r %d %d\\n", prob, bit);
  return bit;
}

static INLINE int read_coeff(vpx_reader *r, const vpx_prob *probs, int n,'''),
])
print('wrote', OUT)
