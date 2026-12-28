/*
 * Scripted VP8 encodes through the vpx encoder API. The C# mirror is
 * test/SIPSorcery.VP8.TestVectors/EncodeScript.cs.
 *
 * A script line is "name key=value ...". Keys (all optional):
 *   w h frames kind seed fps cpu end(cbr|vbr|cq) kbps minq maxq cq
 *   kfmax kfauto(0|1) er(error resilient, bits as g_error_resilient) sharp
 *   sthresh drop resize under over buf bufinit bufopt gfboost maxintra
 *   threads parts(token partitions, log2) screen tune(0 psnr, 1 ssim) lag
 *   dl(rt|good) aar(auto alt ref)
 *   noise(must be 0 without the denoiser) ts(temporal layers 1..3)
 * Per-frame events, comma separated:
 *   ev=kf@N,kbps@N=K,size@N=WxH,flags@N=HEX,map@N (active map),roi@N,scale@N=HV
 */
#ifndef VP8REF_ENCODE_RUN_H
#define VP8REF_ENCODE_RUN_H

#include <stdint.h>
#include <stdio.h>

typedef struct {
  void (*on_packet)(void *user, const void *buf, size_t sz, int64_t pts, uint32_t flags,
                    int frame_index);
  void *user;
  int w, h, fps; /* the first frame's size, for the IVF header */
} encode_sink;

/* Runs one script line. Returns 0 on success; prints errors to stderr. */
int encode_run(const char *line, encode_sink *sink, char *name_out, size_t name_cap);

/* As encode_run, on the frames of a raw I420 file, and returns the time spent
 * in vpx_codec_encode and vpx_codec_get_cx_data in *ms. */
int encode_run_yuv(const char *line, const char *yuv, encode_sink *sink, char *name_out,
                   size_t name_cap, double *ms);

#endif
