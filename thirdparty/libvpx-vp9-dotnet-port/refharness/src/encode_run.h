/*
 * Scripted VP9 encodes through the vpx encoder API, shared by vp9ref (the
 * realtime-only oracle) and vp9corpus (decoder test streams from the full
 * encoder). The C# mirror is test/SIPSorcery.VP9.TestVectors/EncodeScript.cs.
 *
 * A script line is "name key=value ...". Keys (all optional):
 *   w h frames kind seed fmt(420|422|440|444) fps
 *   mode(rt|good|best) pass(1|2) cpu end(cbr|vbr|cq|q) kbps minq maxq cq
 *   lag aar(auto alt ref) arnr_max arnr_str kfmax kfmin kfauto(0|1)
 *   tcols trows er(error resilient) fpd(frame parallel) lossless aq sharp
 *   sthresh drop resize rup rdown under over buf bufinit bufopt
 *   tune(0 default,1 screen) gfboost maxintra threads
 *   rowmt(0|1) noise(0) postdrop(0|1) lf(disable loop filter: 0|1|2)
 *   ts(temporal layers 1..3, uses the 0101/0212 patterns)
 * Per-frame events, comma separated:
 *   ev=kf@N,kbps@N=K,size@N=WxH,flags@N=HEX
 */
#ifndef VP9REF_ENCODE_RUN_H
#define VP9REF_ENCODE_RUN_H

#include <stdint.h>
#include <stdio.h>

typedef struct {
  /* Called for each output packet. */
  void (*on_packet)(void *user, const void *buf, size_t sz, int64_t pts, uint32_t flags,
                    int frame_index);
  void *user;
  /* The first frame size, for the IVF header. */
  int w, h, fps;
} encode_sink;

/* Runs one script line. Returns 0 on success; prints errors to stderr. */
int encode_run(const char *line, encode_sink *sink, char *name_out, size_t name_cap);

#endif
