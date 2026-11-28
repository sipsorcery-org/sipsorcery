/*
 * vp9ref: the C-only realtime-only libvpx oracle for the SIPSorcery.VP9 port.
 *
 *   vp9ref decode <dir> <out.tsv>         per-frame MD5 of every *.ivf in dir
 *   vp9ref headers <dir> <out.tsv>        per-frame header tags of every *.ivf
 *   vp9ref yuv <in.ivf> <out.yuv>         decoded frames as raw planes (debug)
 *   vp9ref encode <script> <out.tsv> [ivfdir]  scripted realtime encodes
 *   vp9ref kernels <out.tsv>              vpx_dsp / vp9 kernel fixtures
 *
 * TSV files are LF, one row per frame (decode/headers) or per packet (encode).
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <windows.h>

#include "encode_run.h"
#include "ivf.h"
#include "md5_utils.h"
#include "vp9/common/vp9_onyxc_int.h"
#include "vp9/decoder/vp9_decoder.h"
#include "vp9/vp9_dx_iface.h"
#include "vpx/vp8dx.h"
#include "vpx/vpx_decoder.h"

int kernels_main(FILE *out);

static void md5_hex(const uint8_t digest[16], char out[33]) {
  int i;
  for (i = 0; i < 16; ++i) sprintf(out + i * 2, "%02x", digest[i]);
  out[32] = 0;
}

static void image_md5(const vpx_image_t *img, char out[33]) {
  MD5Context md5;
  uint8_t digest[16];
  int plane;
  MD5Init(&md5);
  for (plane = 0; plane < 3; ++plane) {
    const uint8_t *buf = img->planes[plane];
    const int w = plane ? (int)((img->d_w + img->x_chroma_shift) >> img->x_chroma_shift)
                        : (int)img->d_w;
    const int h = plane ? (int)((img->d_h + img->y_chroma_shift) >> img->y_chroma_shift)
                        : (int)img->d_h;
    int y;
    for (y = 0; y < h; ++y) {
      MD5Update(&md5, buf, (unsigned)w);
      buf += img->stride[plane];
    }
  }
  MD5Final(digest, &md5);
  md5_hex(digest, out);
}

/* Sorted list of *.ivf names in a directory. */
static int list_ivf(const char *dir, char ***names) {
  char pattern[MAX_PATH];
  WIN32_FIND_DATAA fd;
  HANDLE h;
  int n = 0, cap = 0;
  *names = NULL;
  snprintf(pattern, sizeof(pattern), "%s\\*.ivf", dir);
  h = FindFirstFileA(pattern, &fd);
  if (h == INVALID_HANDLE_VALUE) return 0;
  do {
    if (n == cap) {
      cap = cap ? cap * 2 : 64;
      *names = (char **)realloc(*names, sizeof(char *) * cap);
    }
    (*names)[n++] = _strdup(fd.cFileName);
  } while (FindNextFileA(h, &fd));
  FindClose(h);
  {
    int i, j;
    for (i = 0; i < n; ++i)
      for (j = i + 1; j < n; ++j)
        if (strcmp((*names)[i], (*names)[j]) > 0) {
          char *t = (*names)[i];
          (*names)[i] = (*names)[j];
          (*names)[j] = t;
        }
  }
  return n;
}

/* Decodes one IVF, writing "name\tpacket\tframe\tw\th\tmd5" rows (or an error row). */
static int decode_file(const char *dir, const char *name, FILE *out, FILE *yuv) {
  char path[MAX_PATH];
  FILE *f;
  int w, h;
  uint32_t fourcc;
  vpx_codec_ctx_t codec;
  vpx_codec_dec_cfg_t cfg = { 1, 0, 0 };
  uint8_t *buf = NULL;
  size_t sz = 0, cap = 0;
  int64_t pts;
  int packet = 0, frame = 0;
  snprintf(path, sizeof(path), "%s\\%s", dir, name);
  f = fopen(path, "rb");
  if (!f || !ivf_read_header(f, &w, &h, &fourcc)) {
    fprintf(stderr, "cannot read %s\n", path);
    return -1;
  }
  if (vpx_codec_dec_init(&codec, vpx_codec_vp9_dx(), &cfg, 0)) return -1;
  while (ivf_read_frame(f, &buf, &sz, &cap, &pts)) {
    vpx_codec_iter_t iter = NULL;
    vpx_image_t *img;
    const vpx_codec_err_t err = vpx_codec_decode(&codec, buf, (unsigned)sz, NULL, 0);
    if (err) {
      fprintf(out, "%s\t%d\terr\t%d\n", name, packet, (int)err);
    }
    while ((img = vpx_codec_get_frame(&codec, &iter)) != NULL) {
      char md5[33];
      image_md5(img, md5);
      fprintf(out, "%s\t%d\t%d\t%u\t%u\t%s\n", name, packet, frame, img->d_w, img->d_h, md5);
      if (yuv) {
        int plane;
        for (plane = 0; plane < 3; ++plane) {
          const int pw = plane ? (int)((img->d_w + img->x_chroma_shift) >> img->x_chroma_shift) : (int)img->d_w;
          const int ph = plane ? (int)((img->d_h + img->y_chroma_shift) >> img->y_chroma_shift) : (int)img->d_h;
          int y;
          for (y = 0; y < ph; ++y) fwrite(img->planes[plane] + y * img->stride[plane], 1, (size_t)pw, yuv);
        }
      }
      ++frame;
    }
    ++packet;
  }
  vpx_codec_destroy(&codec);
  free(buf);
  fclose(f);
  return 0;
}

static int cmd_decode(const char *dir, const char *outpath) {
  char **names;
  const int n = list_ivf(dir, &names);
  int i;
  FILE *out = fopen(outpath, "wb");
  if (!out) return 1;
  for (i = 0; i < n; ++i) {
    decode_file(dir, names[i], out, NULL);
    free(names[i]);
  }
  free(names);
  fclose(out);
  printf("decoded %d streams\n", n);
  return 0;
}

static int cmd_yuv(const char *inpath, const char *outpath) {
  char dir[MAX_PATH];
  const char *slash = strrchr(inpath, '\\');
  const char *slash2 = strrchr(inpath, '/');
  FILE *yuv;
  FILE *nul;
  if (slash2 > slash) slash = slash2;
  if (!slash) return 1;
  memcpy(dir, inpath, (size_t)(slash - inpath));
  dir[slash - inpath] = 0;
  yuv = fopen(outpath, "wb");
  nul = fopen("NUL", "wb");
  decode_file(dir, slash + 1, nul, yuv);
  fclose(yuv);
  fclose(nul);
  return 0;
}

/* --- headers ------------------------------------------------------------- */

static void dump_header(FILE *out, const char *name, int packet, int sub,
                        vpx_codec_ctx_t *codec, int err) {
  vpx_codec_alg_priv_t *const ctx = (vpx_codec_alg_priv_t *)codec->priv;
  VP9Decoder *pbi;
  VP9_COMMON *cm;
  int scaled = 0, r;
  if (!ctx || !ctx->pbi) return;
  pbi = ctx->pbi;
  cm = &pbi->common;
  if (!cm->show_existing_frame && !cm->intra_only && cm->frame_type != KEY_FRAME) {
    for (r = 0; r < REFS_PER_FRAME; ++r) {
      const RefBuffer *rb = &cm->frame_refs[r];
      if (rb->buf && (rb->buf->y_crop_width != cm->width || rb->buf->y_crop_height != cm->height))
        scaled = 1;
    }
  }
  fprintf(out,
          "%s\t%d\t%d\terr=%d\tprofile=%d\tss=%d%d\tsize=%dx%d\tkey=%d\tintra_only=%d\tshow=%d\t"
          "show_existing=%d\ter=%d\trefresh_ctx=%d\tfpd=%d\treset_ctx=%d\tctx_idx=%d\t"
          "interp=%d\thp=%d\tref_mode=%d\ttx_mode=%d\tq=%d\tlossless=%d\tseg=%d\tseg_map=%d\t"
          "seg_temporal=%d\tseg_data=%d\tlf=%d\tsharp=%d\tlf_delta=%d\ttile_cols=%d\ttile_rows=%d\t"
          "scaled=%d\n",
          name, packet, sub, err, (int)cm->profile, cm->subsampling_x, cm->subsampling_y,
          cm->width, cm->height, cm->frame_type == KEY_FRAME, cm->intra_only, cm->show_frame,
          cm->show_existing_frame, cm->error_resilient_mode, cm->refresh_frame_context,
          cm->frame_parallel_decoding_mode, cm->reset_frame_context, cm->frame_context_idx,
          (int)cm->interp_filter, cm->allow_high_precision_mv, (int)cm->reference_mode,
          (int)cm->tx_mode, cm->base_qindex, pbi->mb.lossless, cm->seg.enabled,
          cm->seg.update_map, cm->seg.temporal_update, cm->seg.update_data, cm->lf.filter_level,
          cm->lf.sharpness_level, cm->lf.mode_ref_delta_enabled, cm->log2_tile_cols,
          cm->log2_tile_rows, scaled);
}

static int headers_file(const char *dir, const char *name, FILE *out) {
  char path[MAX_PATH];
  FILE *f;
  int w, h;
  uint32_t fourcc;
  vpx_codec_ctx_t codec;
  vpx_codec_dec_cfg_t cfg = { 1, 0, 0 };
  uint8_t *buf = NULL;
  size_t sz = 0, cap = 0;
  int64_t pts;
  int packet = 0;
  snprintf(path, sizeof(path), "%s\\%s", dir, name);
  f = fopen(path, "rb");
  if (!f || !ivf_read_header(f, &w, &h, &fourcc)) return -1;
  if (vpx_codec_dec_init(&codec, vpx_codec_vp9_dx(), &cfg, 0)) return -1;
  while (ivf_read_frame(f, &buf, &sz, &cap, &pts)) {
    uint32_t sizes[8];
    int count = 0, i;
    const uint8_t *p = buf;
    vp9_parse_superframe_index(buf, sz, sizes, &count, NULL, NULL);
    if (count == 0) {
      sizes[0] = (uint32_t)sz;
      count = 1;
    }
    for (i = 0; i < count; ++i) {
      vpx_codec_iter_t iter = NULL;
      const int err = (int)vpx_codec_decode(&codec, p, sizes[i], NULL, 0);
      dump_header(out, name, packet, i, &codec, err);
      while (vpx_codec_get_frame(&codec, &iter) != NULL) {
      }
      p += sizes[i];
    }
    ++packet;
  }
  vpx_codec_destroy(&codec);
  free(buf);
  fclose(f);
  return 0;
}

static int cmd_headers(const char *dir, const char *outpath) {
  char **names;
  const int n = list_ivf(dir, &names);
  int i;
  FILE *out = fopen(outpath, "wb");
  if (!out) return 1;
  for (i = 0; i < n; ++i) {
    headers_file(dir, names[i], out);
    free(names[i]);
  }
  free(names);
  fclose(out);
  return 0;
}

/* --- encode -------------------------------------------------------------- */

typedef struct {
  FILE *tsv;
  FILE *ivf;
  const char *name;
  int npackets;
  int64_t total;
} enc_ctx;

static void on_packet(void *user, const void *buf, size_t sz, int64_t pts, uint32_t flags,
                      int frame_index) {
  enc_ctx *e = (enc_ctx *)user;
  MD5Context md5;
  uint8_t digest[16];
  char hex[33];
  MD5Init(&md5);
  MD5Update(&md5, (const uint8_t *)buf, (unsigned)sz);
  MD5Final(digest, &md5);
  md5_hex(digest, hex);
  fprintf(e->tsv, "%s\t%d\t%d\t%lld\t%u\t%u\t%s\n", e->name, e->npackets, frame_index,
          (long long)pts, (unsigned)sz, flags, hex);
  if (e->ivf) ivf_write_frame(e->ivf, buf, sz, pts);
  e->npackets++;
  e->total += (int64_t)sz;
}

static int cmd_encode(const char *script, const char *outpath, const char *ivfdir) {
  FILE *in = fopen(script, "rb");
  FILE *out = fopen(outpath, "wb");
  char line[2048];
  int failures = 0, count = 0;
  if (!in || !out) return 1;
  while (fgets(line, sizeof(line), in)) {
    char name[256];
    enc_ctx e;
    encode_sink sink;
    char *s = line;
    while (*s == ' ' || *s == '\t') ++s;
    if (*s == '#' || *s == '\r' || *s == '\n' || *s == 0) continue;
    memset(&e, 0, sizeof(e));
    memset(&sink, 0, sizeof(sink));
    e.tsv = out;
    sink.on_packet = on_packet;
    sink.user = &e;
    /* Name first, so packets can be labelled. */
    if (sscanf(s, "%255s", name) != 1) continue;
    e.name = name;
    if (ivfdir) {
      char path[MAX_PATH];
      snprintf(path, sizeof(path), "%s\\%s.ivf", ivfdir, name);
      e.ivf = fopen(path, "wb");
      ivf_write_header(e.ivf, 0, 0, 30, 1, 0);
    }
    {
      char name2[256];
      if (encode_run(s, &sink, name2, sizeof(name2))) {
        fprintf(out, "%s\tFAILED\n", name);
        ++failures;
      }
    }
    if (e.ivf) {
      fseek(e.ivf, 0, SEEK_SET);
      ivf_write_header(e.ivf, sink.w, sink.h, sink.fps, 1, e.npackets);
      fclose(e.ivf);
    }
    ++count;
    printf("%-40s %4d packets %8lld bytes\n", name, e.npackets, (long long)e.total);
  }
  fclose(in);
  fclose(out);
  printf("%d configs, %d failed\n", count, failures);
  return failures ? 2 : 0;
}

int main(int argc, char **argv) {
  if (argc >= 4 && !strcmp(argv[1], "decode")) return cmd_decode(argv[2], argv[3]);
  if (argc >= 4 && !strcmp(argv[1], "headers")) return cmd_headers(argv[2], argv[3]);
  if (argc >= 4 && !strcmp(argv[1], "yuv")) return cmd_yuv(argv[2], argv[3]);
  if (argc >= 4 && !strcmp(argv[1], "encode"))
    return cmd_encode(argv[2], argv[3], argc >= 5 ? argv[4] : NULL);
  if (argc >= 3 && !strcmp(argv[1], "kernels")) {
    FILE *out = fopen(argv[2], "wb");
    int rc;
    if (!out) return 1;
    rc = kernels_main(out);
    fclose(out);
    return rc;
  }
  fprintf(stderr,
          "usage: vp9ref decode <dir> <out.tsv> | headers <dir> <out.tsv> | yuv <in.ivf> <out.yuv>\n"
          "              | encode <script> <out.tsv> [ivfdir] | kernels <out.tsv>\n");
  return 1;
}
