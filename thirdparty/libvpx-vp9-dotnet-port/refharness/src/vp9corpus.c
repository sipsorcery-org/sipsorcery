/*
 * vp9corpus: writes decoder test streams with the full (not realtime-only)
 * C-only libvpx encoder, so the corpus covers the tools the realtime encoder
 * never uses: alt-ref and hidden frames, compound prediction, two-pass rate
 * control, good/best quality mode decisions.
 *
 *   vp9corpus <script> <outdir>     one <name>.ivf per script line (encode_run.h)
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "encode_run.h"
#include "ivf.h"

typedef struct {
  FILE *ivf;
  int n;
  long long total;
} corpus_ctx;

static void on_packet(void *user, const void *buf, size_t sz, int64_t pts, uint32_t flags,
                      int frame_index) {
  corpus_ctx *c = (corpus_ctx *)user;
  (void)flags;
  (void)frame_index;
  ivf_write_frame(c->ivf, buf, sz, pts);
  c->n++;
  c->total += (long long)sz;
}

int main(int argc, char **argv) {
  FILE *in;
  char line[2048];
  int failures = 0;
  if (argc < 3) {
    fprintf(stderr, "usage: vp9corpus <script> <outdir>\n");
    return 1;
  }
  in = fopen(argv[1], "rb");
  if (!in) return 1;
  while (fgets(line, sizeof(line), in)) {
    char name[256], name2[256], path[1024];
    corpus_ctx c;
    encode_sink sink;
    char *s = line;
    while (*s == ' ' || *s == '\t') ++s;
    if (*s == '#' || *s == '\r' || *s == '\n' || *s == 0) continue;
    if (sscanf(s, "%255s", name) != 1) continue;
    snprintf(path, sizeof(path), "%s/%s.ivf", argv[2], name);
    memset(&c, 0, sizeof(c));
    memset(&sink, 0, sizeof(sink));
    c.ivf = fopen(path, "wb");
    if (!c.ivf) return 1;
    ivf_write_header(c.ivf, 0, 0, 30, 1, 0);
    sink.on_packet = on_packet;
    sink.user = &c;
    if (encode_run(s, &sink, name2, sizeof(name2))) {
      fprintf(stderr, "%s FAILED\n", name);
      ++failures;
    }
    fseek(c.ivf, 0, SEEK_SET);
    ivf_write_header(c.ivf, sink.w, sink.h, sink.fps, 1, c.n);
    fclose(c.ivf);
    printf("%-40s %4d packets %8lld bytes\n", name, c.n, c.total);
  }
  fclose(in);
  return failures ? 2 : 0;
}
