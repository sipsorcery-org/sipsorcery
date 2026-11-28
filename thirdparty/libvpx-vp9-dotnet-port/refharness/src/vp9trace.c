/*
 * vp9trace: decodes one IVF with the instrumented C decoder (trace/, made by
 * tools/mktrace.py) and writes its trace: "f <packet>" per packet, then the
 * "b ..." and "r ..." lines the hooks print. SIPSorcery.VP9 writes the same
 * format under VP9_TRACE, so a diff finds the first divergence.
 *
 *   vp9trace <in.ivf> <out.txt> [max_packets]
 */
#include <stdio.h>
#include <stdlib.h>

#include "ivf.h"
#include "vpx/vp8dx.h"
#include "vpx/vpx_decoder.h"

FILE *vp9_trace_file = NULL;

int main(int argc, char **argv) {
  FILE *f;
  int w, h, packet = 0, max_packets;
  uint32_t fourcc;
  vpx_codec_ctx_t codec;
  vpx_codec_dec_cfg_t cfg = { 1, 0, 0 };
  uint8_t *buf = NULL;
  size_t sz = 0, cap = 0;
  int64_t pts;
  if (argc < 3) {
    fprintf(stderr, "usage: vp9trace <in.ivf> <out.txt> [max_packets]\n");
    return 1;
  }
  max_packets = argc > 3 ? atoi(argv[3]) : 1 << 30;
  f = fopen(argv[1], "rb");
  if (!f || !ivf_read_header(f, &w, &h, &fourcc)) return 1;
  vp9_trace_file = fopen(argv[2], "wb");
  if (!vp9_trace_file) return 1;
  if (vpx_codec_dec_init(&codec, vpx_codec_vp9_dx(), &cfg, 0)) return 1;
  while (packet < max_packets && ivf_read_frame(f, &buf, &sz, &cap, &pts)) {
    vpx_codec_iter_t iter = NULL;
    fprintf(vp9_trace_file, "f %d\n", packet);
    if (vpx_codec_decode(&codec, buf, (unsigned)sz, NULL, 0))
      fprintf(vp9_trace_file, "err %d\n", (int)codec.err);
    while (vpx_codec_get_frame(&codec, &iter) != NULL) {
    }
    ++packet;
  }
  vpx_codec_destroy(&codec);
  fclose(vp9_trace_file);
  fclose(f);
  free(buf);
  return 0;
}
