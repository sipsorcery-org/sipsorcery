#!/usr/bin/env python3
"""simd.py - points the port's rtcd entries at their SIMD kernels.

Usage: simd.py <pruned> <SIPSorcery.VP9 dir>

Every `internal static <type> NAME_simd(` in <SIPSorcery.VP9>/simd/*.cs is the
SIMD form of the rtcd entry NAME. In the pruned tree's copies of the rtcd
headers (copied from refharness/config/rt, which the C reference builds keep
using as they are), each such entry's

    RET NAME_c(ARGS);
    #define NAME NAME_c

becomes

    RET NAME_c(ARGS);
    RET NAME_simd(ARGS);
    #define NAME NAME_simd

so `c2cs.py scan` registers the SIMD kernel's prototype and the translator
expands NAME to it at every call site, as upstream's rtcd.pl would for a CPU
with the instruction set. A SIMD kernel without an rtcd entry is an error.
Run it after copying the headers and before the scan.
"""
import glob
import os
import re
import sys

HEADERS = ['vpx_dsp_rtcd.h', 'vp9_rtcd.h', 'vpx_scale_rtcd.h']


def simd_kernels(root):
    names = set()
    for f in glob.glob(os.path.join(root, 'simd', '*.cs')):
        src = open(f, encoding='utf-8').read()
        names.update(re.findall(r'internal static [\w*]+ (\w+)_simd\(', src))
    return names


def main():
    pruned, root = sys.argv[1:3]
    kernels = simd_kernels(root)
    done = set()
    for h in HEADERS:
        path = os.path.join(pruned, h)
        text = open(path, encoding='utf-8', newline='').read()

        def repl(m):
            ret, name, args = m.group(1).rstrip(), m.group(2), m.group(3)
            if name not in kernels:
                return m.group(0)
            done.add(name)
            return '%s %s_c(%s);\n%s %s_simd(%s);\n#define %s %s_simd' % (ret, name, args, ret, name, args, name, name)

        text = re.sub(r'^([^\n;#]*?)\b(\w+)_c\(([^;]*)\);\n#define \2 \2_c$', repl, text, flags=re.M)
        open(path, 'w', encoding='utf-8', newline='').write(text)
    missing = sorted(kernels - done)
    if missing:
        sys.exit('simd.py: SIMD kernels without an rtcd entry: ' + ', '.join(missing))
    print('simd.py: %d rtcd entries point at SIMD kernels' % len(done))


if __name__ == '__main__':
    main()
