#!/usr/bin/env python3
"""merge_layers.py <in.ivf> <out.ivf>: the IVF with the frames of one timestamp made one frame."""
import struct
import sys

b = open(sys.argv[1], 'rb').read()
units, k = [], 32
while k + 12 <= len(b):
    n, pts = struct.unpack_from('<IQ', b, k)
    d = b[k + 12:k + 12 + n]
    if units and units[-1][0] == pts:
        units[-1][1] += d
    else:
        units.append([pts, bytearray(d)])
    k += 12 + n
with open(sys.argv[2], 'wb') as f:
    f.write(b[:24] + struct.pack('<II', len(units), 0))
    for pts, d in units:
        f.write(struct.pack('<IQ', len(d), pts) + bytes(d))
