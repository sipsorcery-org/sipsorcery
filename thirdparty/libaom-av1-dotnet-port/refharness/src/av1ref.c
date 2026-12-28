/*
 * av1ref: the C-only libaom oracle for the SIPSorcery.AV1 decoder.
 *
 *   av1ref decode <dir> <out.tsv> [all]   per-frame MD5 of every *.ivf in dir; all: with
 *                                         AV1D_SET_OUTPUT_ALL_LAYERS
 *   av1ref damage <dir> <out.tsv> [threads] the same with damaged frames: error, corrupted, MD5
 *   av1ref dectime <in.ivf> [threads]     time a decoded frame
 *   av1ref yuv <in.ivf> <out.yuv>         decoded frames as raw planes (debug)
 *
 * TSV files are LF, one row per frame. Every allocation is zeroed, as the port's are, so what
 * a damaged stream shows doesn't depend on what the heap held.
 */
#include <malloc.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <windows.h>

#include "aom/aom_decoder.h"
#include "aom/aomdx.h"
#include "common/md5_utils.h"
#include "ivf.h"

/* These stand in for the library's aom_mem.c. */
void *aom_memalign(size_t align, size_t size) {
  void *p = _aligned_malloc(size ? size : 1, align < 16 ? 16 : align);
  if (p) memset(p, 0, size);
  return p;
}
void *aom_malloc(size_t size) { return aom_memalign(16, size); }
void *aom_calloc(size_t num, size_t size) { return aom_memalign(16, num * size); }
void aom_free(void *memblk) { _aligned_free(memblk); }

static void md5_hex(const uint8_t digest[16], char out[33]) {
  int i;
  for (i = 0; i < 16; ++i) sprintf(out + i * 2, "%02x", digest[i]);
  out[32] = 0;
}

static void image_md5(const aom_image_t *img, char out[33]) {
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


static int open_decoder(aom_codec_ctx_t *codec, int threads) {
  aom_codec_dec_cfg_t cfg = { 0, 0, 0, 1 };
  cfg.threads = (unsigned)threads;
  return aom_codec_dec_init(codec, aom_codec_av1_dx(), &cfg, 0);
}

static void write_yuv(const aom_image_t *img, FILE *yuv) {
  int plane, y;
  for (plane = 0; plane < 3; ++plane) {
    const int pw = plane ? (int)((img->d_w + img->x_chroma_shift) >> img->x_chroma_shift) : (int)img->d_w;
    const int ph = plane ? (int)((img->d_h + img->y_chroma_shift) >> img->y_chroma_shift) : (int)img->d_h;
    for (y = 0; y < ph; ++y) fwrite(img->planes[plane] + y * img->stride[plane], 1, (size_t)pw, yuv);
  }
}

/* Decodes one IVF, writing "name\tpacket\tframe\tw\th\tmd5" rows (or an error row). */
static int decode_file(const char *dir, const char *name, FILE *out, FILE *yuv, int all) {
  char path[MAX_PATH];
  FILE *f;
  int w, h;
  uint32_t fourcc;
  aom_codec_ctx_t codec;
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
  if (open_decoder(&codec, 1)) return -1;
  if (all) aom_codec_control(&codec, AV1D_SET_OUTPUT_ALL_LAYERS, 1);
  while (ivf_read_frame(f, &buf, &sz, &cap, &pts)) {
    aom_codec_iter_t iter = NULL;
    aom_image_t *img;
    const aom_codec_err_t err = aom_codec_decode(&codec, buf, sz, NULL);
    if (err) fprintf(out, "%s\t%d\terr\t%d\n", name, packet, (int)err);
    while ((img = aom_codec_get_frame(&codec, &iter)) != NULL) {
      char md5[33];
      image_md5(img, md5);
      fprintf(out, "%s\t%d\t%d\t%u\t%u\t%s\n", name, packet, frame, img->d_w, img->d_h, md5);
      if (yuv) write_yuv(img, yuv);
      ++frame;
    }
    ++packet;
  }
  aom_codec_destroy(&codec);
  free(buf);
  fclose(f);
  return 0;
}

static int cmd_decode(const char *dir, const char *outpath, int all) {
  char **names;
  const int n = list_ivf(dir, &names);
  int i;
  FILE *out = fopen(outpath, "wb");
  if (!out) return 1;
  for (i = 0; i < n; ++i) {
    decode_file(dir, names[i], out, NULL, all);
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
  FILE *yuv, *nul;
  if (slash2 > slash) slash = slash2;
  if (!slash) return 1;
  memcpy(dir, inpath, (size_t)(slash - inpath));
  dir[slash - inpath] = 0;
  yuv = fopen(outpath, "wb");
  nul = fopen("NUL", "wb");
  decode_file(dir, slash + 1, nul, yuv, 0);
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
 * (decoded as an empty one) or left out. The C#
 * mirror is test/SIPSorcery.AV1.TestVectors/DamagedStreamTests.cs. Returns 0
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

static int damage_file(const char *dir, const char *name, uint32_t seed0, FILE *out, int threads) {
  char path[MAX_PATH];
  FILE *f;
  int w, h;
  uint32_t fourcc, seed = seed0;
  aom_codec_ctx_t codec;
  uint8_t *buf = NULL;
  size_t sz = 0, cap = 0;
  int64_t pts;
  int packet = 0;
  snprintf(path, sizeof(path), "%s\\%s", dir, name);
  f = fopen(path, "rb");
  if (!f || !ivf_read_header(f, &w, &h, &fourcc)) return -1;
  if (open_decoder(&codec, threads)) return -1;
  for (; ivf_read_frame(f, &buf, &sz, &cap, &pts); ++packet) {
    aom_codec_iter_t iter = NULL;
    aom_image_t *img;
    int err, corrupted = 0;
    char md5[33] = "-";
    if (!damage(&seed, buf, &sz)) continue;
    /* Exactly the frame's bytes, so nothing reads the ones before it was cut. */
    {
      uint8_t *exact = sz ? (uint8_t *)malloc(sz) : NULL;
      if (sz) memcpy(exact, buf, sz);
      err = (int)aom_codec_decode(&codec, exact, sz, NULL);
      img = aom_codec_get_frame(&codec, &iter);
      if (img) image_md5(img, md5);
      aom_codec_control(&codec, AOMD_GET_FRAME_CORRUPTED, &corrupted);
      free(exact);
    }
    fprintf(out, "%s\t%u\t%d\t%d\t%d\t%s\n", name, seed0, packet, err, corrupted, md5);
  }
  aom_codec_destroy(&codec);
  free(buf);
  fclose(f);
  return 0;
}

static int cmd_damage(const char *dir, const char *outpath, int threads) {
  char **names;
  const int n = list_ivf(dir, &names);
  int i;
  uint32_t seed;
  FILE *out = fopen(outpath, "wb");
  if (!out) return 1;
  for (i = 0; i < n; ++i) {
    for (seed = 1; seed <= 3; ++seed) {
      damage_file(dir, names[i], seed * 7919u, out, threads);
      fflush(out);
    }
    free(names[i]);
  }
  free(names);
  fclose(out);
  return 0;
}

/* Decodes a file repeatedly and prints the best time a frame. */
static int cmd_dectime(const char *path, int threads) {
  FILE *f = fopen(path, "rb");
  int w, h, n = 0, i, pass;
  uint32_t fourcc;
  static uint8_t *frames[4096];
  static size_t sizes[4096];
  size_t cap;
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
  for (pass = 0; pass < 3; ++pass) {
    aom_codec_ctx_t codec;
    double ms;
    if (open_decoder(&codec, threads)) return 1;
    QueryPerformanceCounter(&t0);
    for (i = 0; i < n; ++i) {
      aom_codec_iter_t iter = NULL;
      aom_codec_decode(&codec, frames[i], sizes[i], NULL);
      aom_codec_get_frame(&codec, &iter);
    }
    QueryPerformanceCounter(&t1);
    ms = 1000.0 * (double)(t1.QuadPart - t0.QuadPart) / (double)fq.QuadPart / n;
    if (ms < best) best = ms;
    aom_codec_destroy(&codec);
  }
  printf("%s %dx%d %d frames %d threads %.2f ms a frame\n", path, w, h, n, threads, best);
  return 0;
}

int main(int argc, char **argv) {
  if (argc >= 4 && !strcmp(argv[1], "decode")) return cmd_decode(argv[2], argv[3], argc > 4);
  if (argc >= 4 && !strcmp(argv[1], "damage")) return cmd_damage(argv[2], argv[3], argc > 4 ? atoi(argv[4]) : 1);
  if (argc == 4 && !strcmp(argv[1], "yuv")) return cmd_yuv(argv[2], argv[3]);
  if (argc >= 3 && !strcmp(argv[1], "dectime")) return cmd_dectime(argv[2], argc > 3 ? atoi(argv[3]) : 1);
  fprintf(stderr, "usage: av1ref decode|damage|dectime|yuv ...\n");
  return 1;
}
