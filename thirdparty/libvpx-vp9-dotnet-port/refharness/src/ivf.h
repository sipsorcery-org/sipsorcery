/* Minimal IVF reader/writer for the SIPSorcery.VP9 reference harness. */
#ifndef VP9REF_IVF_H
#define VP9REF_IVF_H

#include <stdint.h>
#include <stdio.h>

void ivf_write_header(FILE *f, int w, int h, int fps_num, int fps_den, int frames);
void ivf_write_frame(FILE *f, const void *buf, size_t sz, int64_t pts);

/* Returns 1 and fills header fields when the file starts with an IVF header. */
int ivf_read_header(FILE *f, int *w, int *h, uint32_t *fourcc);
/* Reads the next frame into *buf (realloc'd as needed). Returns 1 on success. */
int ivf_read_frame(FILE *f, uint8_t **buf, size_t *sz, size_t *cap, int64_t *pts);

#endif
