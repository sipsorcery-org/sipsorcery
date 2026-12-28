"""Resolve libvpx's config #if blocks for the SIPSorcery.VP9 port configuration.

Usage: python prune.py <libvpx_dir> <out_dir> [file ...]

Only conditions made entirely of known macros are resolved; any other #if is
kept as is (with its #else/#endif). The output is the code the port translates.
"""
import os
import re
import sys

KNOWN = {
    'CONFIG_VP9_HIGHBITDEPTH': 0, 'CONFIG_REALTIME_ONLY': 1, 'CONFIG_VP9_TEMPORAL_DENOISING': 0,
    'CONFIG_INTERNAL_STATS': 0, 'CONFIG_VP9_POSTPROC': 0, 'CONFIG_POSTPROC': 0,
    'CONFIG_MULTITHREAD': 0, 'CONFIG_RATE_CTRL': 0, 'CONFIG_COLLECT_COMPONENT_TIMING': 0,
    'CONFIG_NON_GREEDY_MV': 0, 'CONFIG_FP_MB_STATS': 0, 'CONFIG_BITSTREAM_DEBUG': 0,
    'CONFIG_MISMATCH_DEBUG': 0, 'CONFIG_ENTROPY_STATS': 0, 'CONFIG_SIZE_LIMIT': 0,
    'CONFIG_VP9_ENCODER': 1, 'CONFIG_VP9_DECODER': 1, 'CONFIG_VP9': 1,
    'CONFIG_VP8': 0, 'CONFIG_VP8_ENCODER': 0, 'CONFIG_VP8_DECODER': 0,
    'CONFIG_BETTER_HW_COMPATIBILITY': 0, 'CONFIG_EXPERIMENTAL': 0, 'CONFIG_EMULATE_HARDWARE': 0,
    'CONFIG_ALWAYS_ADJUST_BPM': 0, 'CONFIG_ERROR_CONCEALMENT': 0, 'CONFIG_RUNTIME_CPU_DETECT': 0,
    'CONFIG_DEBUG': 0, 'CONFIG_LIBYUV': 0, 'CONFIG_SMALL': 0, 'CONFIG_OS_SUPPORT': 1,
    'CONFIG_SPATIAL_SVC': 0, 'CONFIG_VP9_TEMPORAL_DENOISING_': 0, 'CONFIG_DECODE_PERF_TESTS': 0,
    'CONFIG_ENCODE_PERF_TESTS': 0, 'CONFIG_CONSISTENT_RECODE': 0, 'CONFIG_INSPECTION': 0,
    'CONFIG_GCOV': 0, 'CONFIG_GPROF': 0, 'CONFIG_ACCOUNTING': 0, 'CONFIG_MSVS': 0,
    'CONFIG_DEPENDENCY_TRACKING': 0, 'CONFIG_PIC': 0,
    'HAVE_MMX': 0, 'HAVE_SSE': 0, 'HAVE_SSE2': 0, 'HAVE_SSE3': 0, 'HAVE_SSSE3': 0,
    'HAVE_SSE4_1': 0, 'HAVE_AVX': 0, 'HAVE_AVX2': 0, 'HAVE_AVX512': 0, 'HAVE_NEON': 0,
    'HAVE_NEON_ASM': 0, 'HAVE_NEON_DOTPROD': 0, 'HAVE_NEON_I8MM': 0, 'HAVE_SVE': 0,
    'HAVE_SVE2': 0, 'HAVE_MIPS32': 0, 'HAVE_DSPR2': 0, 'HAVE_MSA': 0, 'HAVE_MIPS64': 0,
    'HAVE_MMI': 0, 'HAVE_VSX': 0, 'HAVE_LSX': 0, 'HAVE_LASX': 0,
    'ARCH_X86': 0, 'ARCH_X86_64': 0, 'ARCH_ARM': 0, 'ARCH_AARCH64': 0, 'ARCH_MIPS': 0,
    'ARCH_PPC': 0, 'ARCH_LOONGARCH': 0,
    'VPX_ARCH_X86': 0, 'VPX_ARCH_X86_64': 0, 'VPX_ARCH_ARM': 0, 'VPX_ARCH_AARCH64': 0,
    'VPX_ARCH_MIPS': 0, 'VPX_ARCH_PPC': 0, 'VPX_ARCH_LOONGARCH': 0,
    'OUTPUT_YUV_DENOISED': None, 'OUTPUT_YUV_SKINMAP': None, 'OUTPUT_YUV_REC': None,
    'ENABLE_KF_DENOISE': None,   # vp9_encoder.h comments its #define out: undefined
    'OUTPUT_YUV_SRC': None, 'DUMP_REF_FRAME_IMAGES': 0,
    'NEW_MV_MODE_PENALTY': None, '__cplusplus': None, 'DEBUG_THRESH': None,
    'LAYER_DEBUG': None, 'SINGLE_REF': None,
    'CONFIG_COEFFICIENT_RANGE_CHECKING': 0, 'CONFIG_MULTI_RES_ENCODING': 0,
    'LIMIT_QRANGE_FOR_ALTREF_AND_KEY': 1,   # vp9_ratectrl.c's own #define
    '__GNUC__': None, '__has_feature': None, '__clang__': None, '_MSC_VER': 1940, '_M_ARM64': None,
    'OUTPUT_YUV_SVC_SRC': None, 'NEW_DIAMOND_SEARCH': None, 'AGGRESSIVE_VBR': None,
    'TEST_SUPPLEMENTAL_SUPERFRAME_DATA': None, 'INT64_MAX': 0x7fffffffffffffff, '_GNU_SOURCE': 1,
    'VPX_MAX_ALLOCABLE_MEMORY': 1,
    # 64-bit Windows (LLP64), the reference build
    'SIZE_MAX': 0xffffffffffffffff, 'UINT64_MAX': 0xffffffffffffffff,
    'ULONG_MAX': 0xffffffff, 'UINT32_MAX': 0xffffffff, 'INT_MAX': 0x7fffffff,
}

if os.environ.get('PORT_CODEC', 'VP9') == 'VP8':
    KNOWN.update({
        'CONFIG_VP9_ENCODER': 0, 'CONFIG_VP9_DECODER': 0, 'CONFIG_VP9': 0,
        'CONFIG_VP8': 1, 'CONFIG_VP8_ENCODER': 1, 'CONFIG_VP8_DECODER': 1,
        'CONFIG_TEMPORAL_DENOISING': 0, 'CONFIG_ONTHEFLY_BITPACKING': 0,
        'CONFIG_SPATIAL_RESAMPLING': 1,
        # defined in vp8 itself: vp8/common/onyx.h and vp8/encoder/encodeframe.c, onyx_int.h
        'VP8_TEMPORAL_ALT_REF': 0, 'ACT_MEDIAN': 0, 'USE_ACT_INDEX': 0, 'ALT_ACT_MEASURE': 1,
        'OUTPUT_NORM_ACT_STATS': 0, 'M_LOG2_E': None,
        # debugging aids, never defined
        'PACKET_TESTING': None, 'SECTIONBITS_OUTPUT': None, 'MODE_STATS': None, 'SPEEDSTATS': None,
        'DROP_UNCODED_FRAMES': None,
    })


if os.environ.get('PORT_CODEC', 'VP9') == 'AV1':   # libaom's decoder (libaom-av1-dotnet-port), with its threads
    KNOWN.update({
        'CONFIG_VP9_ENCODER': 0, 'CONFIG_VP9_DECODER': 0, 'CONFIG_VP9': 0,
        'CONFIG_AV1_DECODER': 1, 'CONFIG_AV1_ENCODER': 0, 'CONFIG_AV1_HIGHBITDEPTH': 0, 'CONFIG_MULTITHREAD': 1,
        'CONFIG_REALTIME_ONLY': 0, 'CONFIG_QUANT_MATRIX': 1, 'CONFIG_AMVR': 1, 'CONFIG_RD_DEBUG': 0,
        'CONFIG_NORMAL_TILE_MODE': 0, 'CONFIG_CWG_C013': 0, 'CONFIG_AV1_TEMPORAL_DENOISING': 0, 'CONFIG_TUNE_VMAF': 0,
        'CONFIG_SPEED_STATS': 0, 'CONFIG_THREE_PASS': 0, 'CONFIG_DENOISE': 0, 'CONFIG_HIGHWAY': 0, 'CONFIG_PYRAMID_ME': 0,
        'CONFIG_EXCLUDE_SIMD_MISMATCH': 0, 'CONFIG_LPF_MASK': 0, 'HAVE_SSE4_2': 0, 'HAVE_PTHREAD_H': 0, 'HAVE_RVV': 0,
        'AOM_ARCH_X86': 0, 'AOM_ARCH_X86_64': 0, 'AOM_ARCH_ARM': 0, 'AOM_ARCH_AARCH64': 0, 'AOM_ARCH_PPC': 0, 'AOM_ARCH_RISCV': 0,
        'IS_DEC': 1,                       # decodeframe.c's, for reconinter_template.inc
        'TXCOEFF_TIMER': 0, 'TXCOEFF_COST_TIMER': 0, 'EXT_TILE_DEBUG': 1, 'WARPED_MOTION_DEBUG': 0,
        'DO_RANGE_CHECK_CLAMP': 0, 'DEC_MISMATCH_DEBUG': 0, 'USE_LIMITED_PREC_MULT': 0, 'DISABLE_CHROMA_U8X8_OBMC': 0,
        'OD_MEASURE_EC_OVERHEAD': None, 'OD_ACCOUNTING': None, 'NDEBUG': 1, '_WIN32': 1, '__MINGW32__': None, '__APPLE__': None,
        '__STDC_VERSION__': 201112, 'AOM_MAX_ALLOCABLE_MEMORY': None,
    })


# VP8's encoder is translated with its row threads; its decoder, and VP9, without theirs.
THREADED = re.compile(r'vp8/(encoder/.*|vp8_cx_iface\.c|common/onyxc_int\.h|common/generic/systemdependent\.c)$')


def eval_cond(expr):
    """Return True/False if decidable from KNOWN, else None."""
    e = expr.split('//')[0]
    e = re.sub(r'/\*.*?\*/', '', e).strip()
    # defined(X) / defined X
    def repl_defined(m):
        name = m.group(1) or m.group(2)
        if name in KNOWN:
            return '1' if KNOWN[name] is not None else '0'
        raise KeyError(name)
    try:
        e = re.sub(r'defined\s*\(\s*(\w+)\s*\)|defined\s+(\w+)', repl_defined, e)
    except KeyError:
        return None
    e = re.sub(r'\b(0[xX][0-9a-fA-F]+|\d+)[uUlL]+\b', r'\1', e)
    idents = re.findall(r'(?<![\w])[A-Za-z_]\w*', e)
    for name in idents:
        if name not in KNOWN or KNOWN[name] is None:
            return None
    def repl_ident(m):
        return str(KNOWN[m.group(0)])
    e = re.sub(r'(?<![\w])[A-Za-z_]\w*', repl_ident, e)
    e = e.replace('&&', ' and ').replace('||', ' or ')
    e = re.sub(r'!(?!=)', ' not ', e)
    try:
        return bool(eval(e))
    except Exception:
        return None


def prune(lines):
    out = []
    # stack entries: dict(mode='resolved'|'kept', taking=bool, taken=bool, parent_active=bool)
    stack = []

    def active():
        return all(s['taking'] for s in stack if s['mode'] == 'resolved') and \
            all(s.get('active', True) for s in stack)

    i = 0
    n = len(lines)
    while i < n:
        line = lines[i]
        # join continuation lines for directives
        full = line
        j = i
        while full.rstrip('\r\n').endswith('\\') and j + 1 < n and full.lstrip().startswith('#'):
            j += 1
            full = full.rstrip('\r\n')[:-1] + ' ' + lines[j].strip()
        stripped = full.strip()
        m = re.match(r'#\s*(if|ifdef|ifndef|elif|else|endif)\b(.*)', stripped)
        if not m:
            if active():
                out.extend(lines[i:j + 1])
            i = j + 1
            continue
        kind, rest = m.group(1), m.group(2).strip()
        cur_active = active()
        if kind in ('if', 'ifdef', 'ifndef'):
            if kind == 'ifdef':
                name = rest.split()[0]
                cond = (KNOWN[name] is not None) if name in KNOWN else None
            elif kind == 'ifndef':
                name = rest.split()[0]
                cond = (KNOWN[name] is None) if name in KNOWN else None
            else:
                cond = eval_cond(rest)
            if cond is None:
                stack.append({'mode': 'kept', 'taking': True, 'taken': True})
                if cur_active:
                    out.extend(lines[i:j + 1])
            else:
                stack.append({'mode': 'resolved', 'taking': cond, 'taken': cond})
        elif kind == 'elif':
            top = stack[-1]
            if top['mode'] == 'kept':
                if cur_active or True:
                    # emit if the enclosing context is active
                    saved = stack.pop()
                    if active():
                        out.extend(lines[i:j + 1])
                    stack.append(saved)
            else:
                cond = eval_cond(rest)
                if cond is None:
                    # unresolvable elif after resolved if: convert to a kept #if chain
                    if top['taken']:
                        top['taking'] = False
                    else:
                        top['mode'] = 'kept'
                        top['taking'] = True
                        saved = stack.pop()
                        if active():
                            out.append(lines[i].replace('elif', 'if', 1))
                        stack.append(saved)
                else:
                    if top['taken']:
                        top['taking'] = False
                    else:
                        top['taking'] = cond
                        top['taken'] = cond
        elif kind == 'else':
            top = stack[-1]
            if top['mode'] == 'kept':
                saved = stack.pop()
                if active():
                    out.extend(lines[i:j + 1])
                stack.append(saved)
            else:
                top['taking'] = not top['taken']
                top['taken'] = True
        elif kind == 'endif':
            top = stack.pop()
            if top['mode'] == 'kept' and active():
                out.extend(lines[i:j + 1])
        i = j + 1
    return out


def main():
    src, dst = sys.argv[1], sys.argv[2]
    files = sys.argv[3:]
    total = 0
    for f in files:
        with open(os.path.join(src, f), encoding='utf-8', errors='replace') as fh:
            lines = fh.readlines()
        if KNOWN['CONFIG_VP8']:
            KNOWN['CONFIG_MULTITHREAD'] = 1 if THREADED.match(f) else 0
        out = prune(lines)
        # collapse runs of blank lines
        res = []
        for l in out:
            if l.strip() == '' and res and res[-1].strip() == '':
                continue
            res.append(l)
        p = os.path.join(dst, f)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, 'w', encoding='utf-8', newline='\n') as fh:
            fh.writelines(res)
        total += len(res)
        print(f'{len(res):6d} {f}')
    print(f'{total:6d} total')


if __name__ == '__main__':
    main()
