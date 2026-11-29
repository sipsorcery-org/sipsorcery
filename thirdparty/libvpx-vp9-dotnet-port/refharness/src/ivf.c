#include "ivf.h"

#include <stdlib.h>
#include <string.h>

static void put16(uint8_t *p, int v) {
  p[0] = (uint8_t)v;
  p[1] = (uint8_t)(v >> 8);
}
static void put32(uint8_t *p, uint32_t v) {
  p[0] = (uint8_t)v;
  p[1] = (uint8_t)(v >> 8);
  p[2] = (uint8_t)(v >> 16);
  p[3] = (uint8_t)(v >> 24);
}
static uint32_t get32(const uint8_t *p) {
  return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

void ivf_write_header(FILE *f, int w, int h, int fps_num, int fps_den, int frames) {
  uint8_t hdr[32];
  memset(hdr, 0, sizeof(hdr));
  memcpy(hdr, "DKIF", 4);
  put16(hdr + 4, 0);
  put16(hdr + 6, 32);
  memcpy(hdr + 8, "VP90", 4);
  put16(hdr + 12, w);
  put16(hdr + 14, h);
  put32(hdr + 16, (uint32_t)fps_num);
  put32(hdr + 20, (uint32_t)fps_den);
  put32(hdr + 24, (uint32_t)frames);
  fwrite(hdr, 1, 32, f);
}

void ivf_write_frame(FILE *f, const void *buf, size_t sz, int64_t pts) {
  uint8_t hdr[12];
  put32(hdr, (uint32_t)sz);
  put32(hdr + 4, (uint32_t)(pts & 0xffffffff));
  put32(hdr + 8, (uint32_t)((uint64_t)pts >> 32));
  fwrite(hdr, 1, 12, f);
  fwrite(buf, 1, sz, f);
}

int ivf_read_header(FILE *f, int *w, int *h, uint32_t *fourcc) {
  uint8_t hdr[32];
  if (fread(hdr, 1, 32, f) != 32) return 0;
  if (memcmp(hdr, "DKIF", 4) != 0) return 0;
  *fourcc = get32(hdr + 8);
  *w = hdr[12] | (hdr[13] << 8);
  *h = hdr[14] | (hdr[15] << 8);
  return 1;
}

int ivf_read_frame(FILE *f, uint8_t **buf, size_t *sz, size_t *cap, int64_t *pts) {
  uint8_t hdr[12];
  size_t n;
  if (fread(hdr, 1, 12, f) != 12) return 0;
  n = get32(hdr);
  *pts = (int64_t)((uint64_t)get32(hdr + 4) | ((uint64_t)get32(hdr + 8) << 32));
  if (n > *cap) {
    *cap = n;
    *buf = (uint8_t *)realloc(*buf, n);
  }
  if (fread(*buf, 1, n, f) != n) return 0;
  *sz = n;
  return 1;
}
