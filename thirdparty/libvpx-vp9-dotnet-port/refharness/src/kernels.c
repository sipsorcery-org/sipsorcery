/*
 * Kernel fixtures for the SIPSorcery.VP9 port: each ported vpx_dsp / vp9
 * kernel runs on seeded random and edge-case inputs, and one TSV row records
 * the inputs' seed and parameters plus an MD5 of the outputs. The C# unit
 * tests regenerate the same inputs (same xorshift) and compare the MD5.
 *
 * Row format: group \t kernel \t params \t md5
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "kernels.h"

int kernels_main(FILE *out) {
  int rows = 0;
  rows += kernels_dsp_decoder(out);
  rows += kernels_dsp_encoder(out);
  printf("%d kernel rows\n", rows);
  return 0;
}
