/*
 * Shared helpers for the kernel fixtures. The C# mirror is
 * test/SIPSorcery.VP9.UnitTest/KernelFixtures.cs: same xorshift32, same fill
 * order, so both sides build identical inputs from the row's parameters.
 */
#ifndef VP9REF_KERNELS_H
#define VP9REF_KERNELS_H

#include <stdint.h>
#include <stdio.h>

typedef struct {
  uint32_t s;
} krng;

static uint32_t krng_next(krng *r) {
  uint32_t x = r->s;
  x ^= x << 13;
  x ^= x >> 17;
  x ^= x << 5;
  r->s = x;
  return x;
}

/* Seeds are never 0 for xorshift. */
static void krng_seed(krng *r, uint32_t seed) { r->s = seed * 2654435761U + 0x12345U; }

/* Uniform in [lo, hi]. */
static int krng_range(krng *r, int lo, int hi) {
  return lo + (int)(krng_next(r) % (uint32_t)(hi - lo + 1));
}

static void fill_u8(krng *r, uint8_t *b, int n) {
  int i;
  for (i = 0; i < n; ++i) b[i] = (uint8_t)(krng_next(r) >> 24);
}

/* Smooth content: a base value plus +-amp noise, for filters with thresholds. */
static void fill_u8_smooth(krng *r, uint8_t *b, int n, int base, int amp) {
  int i;
  for (i = 0; i < n; ++i) {
    int v = base + krng_range(r, -amp, amp);
    b[i] = (uint8_t)(v < 0 ? 0 : v > 255 ? 255 : v);
  }
}

static void fill_i16(krng *r, int16_t *b, int n, int lo, int hi) {
  int i;
  for (i = 0; i < n; ++i) b[i] = (int16_t)krng_range(r, lo, hi);
}

void kemit(FILE *out, const char *group, const char *kernel, const char *params,
           const void *buf, size_t n);

int kernels_dsp_decoder(FILE *out);
int kernels_dsp_encoder(FILE *out);

#endif
