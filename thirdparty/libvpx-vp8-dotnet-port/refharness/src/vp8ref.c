/*
 * vp8ref: the C-only realtime-only libvpx oracle for the SIPSorcery.VP8 port.
 *
 *   vp8ref decode <dir> <out.tsv>         per-frame MD5 of every *.ivf in dir
 *   vp8ref damage <dir> <out.tsv>         the same with damaged frames: error, corrupted, MD5
 *   vp8ref dectime <in.ivf>               time a decoded frame
 *   vp8ref enctime <in.yuv> <script line> time, size of an encode of a raw I420 file
 *   vp8ref yuv <in.ivf> <out.yuv>         decoded frames as raw planes (debug)
 *   vp8ref encode <script> <out.tsv> [ivfdir]  scripted realtime encodes
 *   vp8ref kernels <out.tsv>              vpx_dsp / vp9 kernel fixtures
 *
 * TSV files are LF, one row per frame (decode/damage) or per packet (encode).
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <windows.h>

#include "vp8_encode_run.h"
#include "ivf.h"
#include "md5_utils.h"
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
  if (vpx_codec_dec_init(&codec, vpx_codec_vp8_dx(), &cfg, 0)) return -1;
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

/* --- damage -------------------------------------------------------------- */

static uint32_t xs(uint32_t *s) {
  uint32_t x = *s;
  x ^= x << 13;
  x ^= x >> 17;
  x ^= x << 5;
  return *s = x;
}

/* Damages a frame as a bad network would, by the seed: 5 in 8 frames are left
 * alone, and the rest cut short, given flipped bits, overwritten in part, lost
 * (decoded as a NULL frame, as libwebrtc marks a loss) or left out. The C#
 * mirror is test/SIPSorcery.VP8.TestVectors/DamagedStreamTests.cs. Returns 0
 * for a frame left out. */
static int damage(uint32_t *seed, uint8_t *buf, size_t *sz) {
  const uint32_t kind = xs(seed) % 16;
  uint32_t i, n;
  if (*sz == 0) return 1;
  switch (kind) {
    case 0: *sz = xs(seed) % *sz; break;
    case 1:
      n = 1 + xs(seed) % 8;
      for (i = 0; i < n; ++i) {
        const uint32_t at = xs(seed) % (uint32_t)*sz;
        buf[at] ^= (uint8_t)(1u << (xs(seed) % 8));
      }
      break;
    case 2: {
      const uint32_t at = xs(seed) % (uint32_t)*sz;
      n = 1 + xs(seed) % 64;
      for (i = 0; i < n && at + i < *sz; ++i) buf[at + i] = (uint8_t)xs(seed);
      break;
    }
    case 3: *sz = 0; break;
    case 4: return 0;
    case 5: { /* the first partition only: past the headers */
      const uint32_t at = 3 + xs(seed) % 40;
      if (at < *sz) buf[at] = (uint8_t)xs(seed);
      break;
    }
    default: break;
  }
  return 1;
}

static int damage_file(const char *dir, const char *name, uint32_t seed0, FILE *out) {
  char path[MAX_PATH];
  FILE *f;
  int w, h;
  uint32_t fourcc, seed = seed0;
  vpx_codec_ctx_t codec;
  vpx_codec_dec_cfg_t cfg = { 1, 0, 0 };
  uint8_t *buf = NULL;
  size_t sz = 0, cap = 0;
  int64_t pts;
  int packet = 0;
  snprintf(path, sizeof(path), "%s\\%s", dir, name);
  f = fopen(path, "rb");
  if (!f || !ivf_read_header(f, &w, &h, &fourcc)) return -1;
  if (vpx_codec_dec_init(&codec, vpx_codec_vp8_dx(), &cfg, 0)) return -1;
  for (; ivf_read_frame(f, &buf, &sz, &cap, &pts); ++packet) {
    vpx_codec_iter_t iter = NULL;
    vpx_image_t *img;
    int err, corrupted = 0;
    char md5[33] = "-";
    if (!damage(&seed, buf, &sz)) continue;
    /* Exactly the frame's bytes, so nothing reads the ones before it was cut. */
    {
      uint8_t *exact = sz ? (uint8_t *)malloc(sz) : NULL;
      if (sz) memcpy(exact, buf, sz);
      err = (int)vpx_codec_decode(&codec, exact, (unsigned)sz, NULL, 0);
      vpx_codec_control(&codec, VP8D_GET_FRAME_CORRUPTED, &corrupted);
      img = vpx_codec_get_frame(&codec, &iter);
      if (img) image_md5(img, md5);
      free(exact);
    }
    fprintf(out, "%s\t%u\t%d\t%d\t%d\t%s\n", name, seed0, packet, err, corrupted, md5);
  }
  vpx_codec_destroy(&codec);
  free(buf);
  fclose(f);
  return 0;
}

static int cmd_damage(const char *dir, const char *outpath) {
  char **names;
  const int n = list_ivf(dir, &names);
  int i;
  uint32_t seed;
  FILE *out = fopen(outpath, "wb");
  if (!out) return 1;
  for (i = 0; i < n; ++i) {
    for (seed = 1; seed <= 2; ++seed) damage_file(dir, names[i], seed * 7919u, out);
    free(names[i]);
  }
  free(names);
  fclose(out);
  return 0;
}

/* Decodes a file repeatedly and prints the best time a frame. */
static int cmd_dectime(const char *path) {
  FILE *f = fopen(path, "rb");
  int w, h, n = 0, i, pass;
  uint32_t fourcc;
  uint8_t *frames[4096];
  size_t sizes[4096], cap;
  int64_t pts;
  double best = 1e9;
  LARGE_INTEGER t0, t1, fq;
  QueryPerformanceFrequency(&fq);
  if (!f || !ivf_read_header(f, &w, &h, &fourcc)) return 1;
  for (; n < 4096; ++n) {
    frames[n] = NULL;
    cap = 0;
    if (!ivf_read_frame(f, &frames[n], &sizes[n], &cap, &pts)) break;
  }
  for (pass = 0; pass < 5; ++pass) {
    vpx_codec_ctx_t codec;
    vpx_codec_dec_cfg_t cfg = { 1, 0, 0 };
    double ms;
    if (vpx_codec_dec_init(&codec, vpx_codec_vp8_dx(), &cfg, 0)) return 1;
    QueryPerformanceCounter(&t0);
    for (i = 0; i < n; ++i) {
      vpx_codec_iter_t iter = NULL;
      vpx_codec_decode(&codec, frames[i], (unsigned)sizes[i], NULL, 0);
      vpx_codec_get_frame(&codec, &iter);
    }
    QueryPerformanceCounter(&t1);
    ms = 1000.0 * (double)(t1.QuadPart - t0.QuadPart) / (double)fq.QuadPart / n;
    if (ms < best) best = ms;
    vpx_codec_destroy(&codec);
  }
  printf("%s %dx%d %d frames %.2f ms a frame\n", path, w, h, n, best);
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

static void count_packet(void *user, const void *buf, size_t sz, int64_t pts, uint32_t flags,
                         int frame_index) {
  enc_ctx *e = (enc_ctx *)user;
  if (e->ivf) ivf_write_frame(e->ivf, buf, sz, pts);
  e->npackets++;
  e->total += (int64_t)sz;
}

static int cmd_enctime(const char *yuv, const char *line) {
  encode_sink sink;
  enc_ctx e;
  char name[256];
  double ms = 0;
  memset(&e, 0, sizeof(e));
  memset(&sink, 0, sizeof(sink));
  sink.on_packet = count_packet;
  sink.user = &e;
  if (encode_run_yuv(line, yuv, &sink, name, sizeof(name), &ms)) return 1;
  printf("%s %d packets %lld bytes %.2f ms a frame\n", name, e.npackets, (long long)e.total,
         ms / (e.npackets ? e.npackets : 1));
  return 0;
}

int main(int argc, char **argv) {
  if (argc >= 4 && !strcmp(argv[1], "decode")) return cmd_decode(argv[2], argv[3]);
  if (argc >= 4 && !strcmp(argv[1], "damage")) return cmd_damage(argv[2], argv[3]);
  if (argc >= 3 && !strcmp(argv[1], "dectime")) return cmd_dectime(argv[2]);
  if (argc >= 4 && !strcmp(argv[1], "enctime")) return cmd_enctime(argv[2], argv[3]);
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
          "usage: vp8ref decode <dir> <out.tsv> | damage <dir> <out.tsv> | yuv <in.ivf> <out.yuv>\n"
          "              | encode <script> <out.tsv> [ivfdir] | kernels <out.tsv>\n");
  return 1;
}
