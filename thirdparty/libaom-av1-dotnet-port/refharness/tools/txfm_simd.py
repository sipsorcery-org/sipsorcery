#!/usr/bin/env python3
"""txfm_simd.py <Decoder dir>: writes simd/txfm1d_simd.cs from common/av1_inv_txfm1d.cs.

The port's one dimensional DCTs and ADSTs are straight lines of butterflies on
arrays of int32. This makes of each a function on vectors of 16-bit lanes, one
transform a lane, 8 (Vector128) or 16 (Vector256) at a time: every array element
of every stage becomes a local, and an input known to be zero is followed through,
so each DCT also comes in forms for only the first few inputs.

What it relies on, and txfm_simd.cs checks before it calls these: that no value
passes 16 bits, so the C's clamps do nothing and sums need no more room.
"""
import re
import sys

ROOT = sys.argv[1]
SRC = open(ROOT + '/common/av1_inv_txfm1d.cs', encoding='utf-8').read()

# function, length, how many of the inputs may be other than zero
FORMS = [('av1_idct4', 4, 4), ('av1_idct8', 8, 4), ('av1_idct8', 8, 8), ('av1_idct16', 16, 4), ('av1_idct16', 16, 8), ('av1_idct16', 16, 16),
         ('av1_idct32', 32, 8), ('av1_idct32', 32, 16), ('av1_idct32', 32, 32), ('av1_idct64', 64, 8), ('av1_idct64', 64, 16), ('av1_idct64', 64, 32),
         ('av1_iadst8', 8, 8), ('av1_iadst16', 16, 16)]


def body(name):
    m = re.search(r'internal static void %s\(.*?\n    \{\n(.*?)\n\}\n' % name, SRC, re.S)
    return re.sub(r'\s+', ' ', re.sub(r'//[^\n]*', '', m.group(1)))


class Gen:
    def __init__(self, name, n, used):
        self.lines, self.count, self.zips = [], 0, {}
        arrays = {'input': ['i%d' % k if k < used else None for k in range(n)], 'output': [None] * n, 'step': [None] * n}
        alias = {'input': 'input'}
        for k in range(used):
            self.lines.append('V i%d = i[%d];' % (k, k))
        for st in body(name).split(';'):
            st = st.strip()
            m = re.match(r'^(bf[01]) = (output|step|input)$', st)
            if m:
                alias[m.group(1)] = m.group(2)
                # a stage writes one array from the other
                continue
            m = re.match(r'^(bf1|output|step)\[(\d+)\] = (.*)$', st)
            if not m:
                if re.search(r'bf1\[|half_btf|output\[|step\[', st) and 'range_check' not in st and 'stackalloc' not in st:
                    raise SystemExit('%s: %s' % (name, st))
                continue
            dst = arrays[alias.get(m.group(1), m.group(1))]
            dst[int(m.group(2))] = self.expr(m.group(3), lambda a, k: arrays[alias.get(a, a)][int(k)])
        for k, v in enumerate(arrays['output']):
            self.lines.append('o[%d] = %s;' % (k, self.val(v)))

    def new(self, e):
        self.count += 1
        self.lines.append('V t%d = %s;' % (self.count, e))
        return 't%d' % self.count

    @staticmethod
    def val(v):
        return 'default' if v is None else v if not v.startswith('-') else '-%s' % v[1:]

    def expr(self, e, get):
        REF = r'(bf0|bf1|input)\[(\d+)\]'
        m = re.match(r'^(-?)%s$' % REF, e)
        if m:
            v = get(m.group(2), m.group(3))
            if v is None or not m.group(1):
                return v
            return self.new('-' + v)
        m = re.match(r'^clamp_value\((-?)%s ([+-]) %s, stage_range\[stage\]\)$' % (REF, REF), e)
        if m:
            a, b = get(m.group(2), m.group(3)), get(m.group(5), m.group(6))
            na, nb = m.group(1) == '-', m.group(4) == '-'
            if a is None and b is None:
                return None
            if b is None:
                return self.new('-' + a) if na else a
            if a is None:
                return self.new('-' + b) if nb else b
            return self.new('%s - %s' % (b, a) if na else '%s %s %s' % (a, '-' if nb else '+', b))
        m = re.match(r'^half_btf\((-?)cospi\[(\d+)\], %s, (-?)cospi\[(\d+)\], %s, cos_bit\)$' % (REF, REF), e)
        if not m:
            raise SystemExit('expression: ' + e)
        a, b = get(m.group(3), m.group(4)), get(m.group(7), m.group(8))
        wa, wb = ('%sC%s' % (m.group(1), m.group(2)), '%sC%s' % (m.group(5), m.group(6)))
        if a is None and b is None:
            return None
        if b is None:
            return self.new('Mul(%s, %s)' % (a, wa))
        if a is None:
            return self.new('Mul(%s, %s)' % (b, wb))
        if wa.lstrip('-') == wb.lstrip('-') == 'C32':
            # the sum fits, so one multiplication does
            if wa == wb:
                return self.new('Mul(%s + %s, %s)' % (a, b, wa))
            return self.new('Mul(%s - %s, C32)' % ((b, a) if wa.startswith('-') else (a, b)))
        if (a, b) not in self.zips:
            k = len(self.zips)
            self.zips[a, b] = k
            self.lines.append('V l%d = ZipLow(%s, %s), h%d = ZipHigh(%s, %s);' % (k, a, b, k, a, b))
        k = self.zips[a, b]
        return self.new('Turn(l%d, h%d, %s, %s)' % (k, k, wa, wb))


HEAD = open(ROOT + '/simd/simd.cs', encoding='utf-8').read()
HEAD = HEAD[:HEAD.index('using System')]
HEAD = re.sub(r'// Description:.*?//\n// Author', '''// Description: The inverse DCTs and ADSTs of av1/common/av1_inv_txfm1d.c on vectors of
// 16-bit lanes, a transform a lane: the C's butterflies, a local for each value.
// The number after the name is how many of the first inputs may not be zero.
// They hold only where no value passes 16 bits, which txfm_simd.cs sees to.
//
// Generated by refharness/tools/txfm_simd.py from common/av1_inv_txfm1d.cs.
//
// Author''', HEAD, flags=re.S).replace('Filename: simd.cs', 'Filename: txfm1d_simd.cs')

COS = [int(x) for x in re.findall(r'-?\d+', re.search(r'av1_cospi_arr_data[^(]*\(\s*(.*?)\);', open(ROOT + '/common/av1_txfm.cs', encoding='utf-8').read(), re.S).group(1))]
C12 = COS[2 * 64:3 * 64]
assert C12[32] == 2896 and C12[16] == 3784, C12[:4]

out = [HEAD, 'using System.Runtime.Intrinsics;\nusing static SIPSorcery.AV1.simd;\nusing static SIPSorcery.AV1.txfm_simd;\n\nnamespace SIPSorcery.AV1;\n']
for bits in (128, 256):
    out.append('internal static unsafe class txfm1d_simd%d\n{' % bits)
    if bits == 128:
        out.append('    // av1_cospi_arr_data for 12 bits')
    out.append('    private const short ' + ', '.join('C%d = %d' % (k, C12[k]) for k in range(1, 64)) + ';\n')
    for name, n, used in FORMS:
        g = Gen(name, n, used)
        short = name.replace('av1_i', '').capitalize()
        out.append('    [MethodImpl(MethodImplOptions.AggressiveOptimization)]')
        out.append('    internal static void %s%s(V* i, V* o)\n    {' % (short, '_%d' % used if used != n else ''))
        out += ['        ' + l for l in g.lines]
        out.append('    }\n')
    out[-1] = '    }'
    out.append('}\n')
    k = len(out)
    out = [x if bits == 256 and i < split else re.sub(r'\bV\b', 'Vector%d<short>' % bits, x) for i, x in enumerate(out)] if bits == 256 else [re.sub(r'\bV\b', 'Vector128<short>', x) for x in out]
    split = len(out)
text = '\n'.join(out)
text = re.sub(r'(private const short )(.*?);', lambda m: m.group(1) + re.sub(r'((?:[^,]+, ){12})', lambda x: x.group(1).rstrip() + '\n        ', m.group(2)) + ';', text)
open(ROOT + '/simd/txfm1d_simd.cs', 'w', encoding='utf-8', newline='\n').write(text)
print('txfm1d_simd.cs: %d transforms, %d lines' % (len(FORMS), text.count('\n')))
