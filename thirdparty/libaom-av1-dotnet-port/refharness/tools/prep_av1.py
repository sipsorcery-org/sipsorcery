#!/usr/bin/env python3
"""prep_av1.py - rewrites the C forms of the pruned libaom sources that c2cs.py doesn't read:

  #include "x.inc"            the file's text, in place (wedge_masks_data.inc, and the inter
                              prediction template decodeframe.c includes)
  enum {...} UENUM1BYTE(X);   enum {...}; typedef uint8_t X;   (the one-byte enums, as MSVC builds them)
  static_assert(...);         dropped

Usage: prep_av1.py <libaom dir> <pruned dir>
"""
import os
import re
import sys

import prune

ENUM = {'UENUM1BYTE': 'uint8_t', 'SENUM1BYTE': 'int8_t', 'UENUM2BYTE': 'uint16_t', 'SENUM2BYTE': 'int16_t',
        'UENUM4BYTE': 'uint32_t', 'SENUM4BYTE': 'int32_t'}


def prep(aom, s):
    def inc(m):
        text = open(os.path.join(aom, m.group(1)), encoding='utf-8').read()
        return ''.join(prune.prune(text.splitlines(True)))
    s = re.sub(r'^#include "([\w/]+\.inc)"\n', inc, s, flags=re.M)
    s = re.sub(r'\}\s*([US]ENUM[124]BYTE)\((\w+)\);', lambda m: '};\ntypedef %s %s;' % (ENUM[m.group(1)], m.group(2)), s)
    s = re.sub(r'\bstatic_assert\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\);[ \t]*\\?\n?', '', s)
    return s


def main():
    aom, pruned = sys.argv[1:3]
    for d, _, fs in os.walk(pruned):
        for f in fs:
            p = os.path.join(d, f)
            s = open(p, encoding='utf-8').read()
            s2 = prep(aom, s)
            if s2 != s:
                open(p, 'w', encoding='utf-8', newline='\n').write(s2)


if __name__ == '__main__':
    main()
