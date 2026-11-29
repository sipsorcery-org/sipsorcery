/*
 * Deterministic synthetic video for the SIPSorcery.VP9 reference harness.
 *
 * Integer only, so the C# mirror (test/SIPSorcery.VP9.TestVectors/Content.cs)
 * makes the same bytes. Kinds:
 *   0 camera : panning blocky texture + gradient + a moving square + noise
 *   1 static : the texture without motion, small noise only
 *   2 fast   : the camera content panning 4x faster, with a scene cut every 24 frames
 *   3 flat   : smooth gradients only (no texture), slow motion
 *   4 cells  : flat grey, and in every third 64x64 block a black and a white
 *              16x16 cell that swap every 3 frames (no noise): two areas of one
 *              block changing by equal and opposite amounts, as a barcode does
 */
#ifndef VP9REF_CONTENT_H
#define VP9REF_CONTENT_H

#include <stdint.h>

uint32_t content_mix(uint32_t x);

/* Fill one frame. Plane pointers/strides as in vpx_image_t; chroma planes are
 * (w + ssx) >> ssx by (h + ssy) >> ssy. */
void content_frame(int kind, uint32_t seed, int frame, int w, int h, int ssx, int ssy,
                   uint8_t *y, int ys, uint8_t *u, int us, uint8_t *v, int vs);

#endif
