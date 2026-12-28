#!/usr/bin/env python3
"""port.py - which pruned libvpx files make up which SIPSorcery.VP9 .cs file.

  port.py gen <pruned_dir> <registry.json> <src/Codecs/SIPSorcery.VP9> <group> [--force]
  port.py usings <src/Codecs/SIPSorcery.VP9>      (print the global using static lines)
  port.py arrays <inline_arrays.cs>         (write the generic inline array types)
  port.py arrays-netstandard <netstandard/inline_arrays.cs>
                                            (the same for the netstandard2.1 build, without [InlineArray])
  port.py sources                           (print the libvpx files prune.py prunes)

Each entry: (output path under src/Codecs/SIPSorcery.VP9, class name, inputs). A
header and the .c of the same name go into one file and class (header first,
so static field initialisers run in C order). Generated files are written only
if they do not exist yet (they are hand-fixed after generation) unless --force.
"""
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
CODEC = os.environ.get('PORT_CODEC', 'VP9')   # VP8: libvpx-vp8-dotnet-port's port_vp8.py

API = [
    ('vpx/vpx_integer.cs', 'vpx_integer', ['vpx/vpx_integer.h']),
    ('vpx/vpx_codec.cs', 'vpx_codec', ['vpx/vpx_codec.h', 'vpx/src/vpx_codec.c']),
    ('vpx/vpx_image.cs', 'vpx_image_c', ['vpx/vpx_image.h', 'vpx/src/vpx_image.c']),
    ('vpx/vpx_frame_buffer.cs', 'vpx_frame_buffer', ['vpx/vpx_frame_buffer.h']),
    ('vpx/vpx_decoder.cs', 'vpx_decoder', ['vpx/vpx_decoder.h', 'vpx/src/vpx_decoder.c']),
    ('vpx/vpx_encoder.cs', 'vpx_encoder', ['vpx/vpx_encoder.h', 'vpx/src/vpx_encoder.c']),
    ('vpx/vpx_ext_ratectrl.cs', 'vpx_ext_ratectrl', ['vpx/vpx_ext_ratectrl.h']),
    ('vpx/vpx_tpl.cs', 'vpx_tpl', ['vpx/vpx_tpl.h']),
    ('vpx/vpx_codec_internal.cs', 'vpx_codec_internal', ['vpx/internal/vpx_codec_internal.h']),
    ('vpx/vp8.cs', 'vp8', ['vpx/vp8.h']),
    ('vpx/vp8dx.cs', 'vp8dx', ['vpx/vp8dx.h']),
    ('vpx/vp8cx.cs', 'vp8cx', ['vpx/vp8cx.h']),
    ('vpx_util/vpx_thread.cs', 'vpx_thread', ['vpx_util/vpx_thread.h', 'vpx_util/vpx_thread.c']),
    ('vpx_util/vpx_timestamp.cs', 'vpx_timestamp', ['vpx_util/vpx_timestamp.h']),
]

DSP_DEC = [
    ('vpx_dsp/prob.cs', 'prob', ['vpx_dsp/prob.h', 'vpx_dsp/prob.c']),
    ('vpx_dsp/bitreader.cs', 'bitreader', ['vpx_dsp/bitreader.h', 'vpx_dsp/bitreader.c']),
    ('vpx_dsp/bitreader_buffer.cs', 'bitreader_buffer', ['vpx_dsp/bitreader_buffer.h', 'vpx_dsp/bitreader_buffer.c']),
    ('vpx_dsp/txfm_common.cs', 'txfm_common', ['vpx_dsp/txfm_common.h']),
    ('vpx_dsp/inv_txfm.cs', 'inv_txfm', ['vpx_dsp/inv_txfm.h', 'vpx_dsp/inv_txfm.c']),
    ('vpx_dsp/intrapred.cs', 'intrapred', ['vpx_dsp/intrapred.c']),
    ('vpx_dsp/loopfilter.cs', 'loopfilter_dsp', ['vpx_dsp/loopfilter.c']),
    ('vpx_dsp/vpx_filter.cs', 'vpx_filter', ['vpx_dsp/vpx_filter.h']),
    ('vpx_dsp/vpx_convolve.cs', 'vpx_convolve', ['vpx_dsp/vpx_convolve.h', 'vpx_dsp/vpx_convolve.c']),
]

SCALE = [
    ('vpx_scale/yv12config.cs', 'yv12config', ['vpx_scale/yv12config.h', 'vpx_scale/generic/yv12config.c']),
    ('vpx_scale/yv12extend.cs', 'yv12extend', ['vpx_scale/generic/yv12extend.c']),
    ('vpx_scale/vpx_scale.cs', 'vpx_scale', ['vpx_scale/vpx_scale.h', 'vpx_scale/generic/vpx_scale.c']),
    ('vpx_scale/gen_scalers.cs', 'gen_scalers', ['vpx_scale/generic/gen_scalers.c']),
]

C = 'vp9/common/'
COMMON = [
    ('common/vp9_common.cs', 'vp9_common', [C + 'vp9_common.h']),
    ('common/vp9_enums.cs', 'vp9_enums', [C + 'vp9_enums.h']),
    ('common/vp9_common_data.cs', 'vp9_common_data', [C + 'vp9_common_data.h', C + 'vp9_common_data.c']),
    ('common/vp9_mv.cs', 'vp9_mv', [C + 'vp9_mv.h']),
    ('common/vp9_entropy.cs', 'vp9_entropy', [C + 'vp9_entropy.h', C + 'vp9_entropy.c']),
    ('common/vp9_entropymode.cs', 'vp9_entropymode', [C + 'vp9_entropymode.h', C + 'vp9_entropymode.c']),
    ('common/vp9_entropymv.cs', 'vp9_entropymv', [C + 'vp9_entropymv.h', C + 'vp9_entropymv.c']),
    ('common/vp9_filter.cs', 'vp9_filter', [C + 'vp9_filter.h', C + 'vp9_filter.c']),
    ('common/vp9_scale.cs', 'vp9_scale', [C + 'vp9_scale.h', C + 'vp9_scale.c']),
    ('common/vp9_seg_common.cs', 'vp9_seg_common', [C + 'vp9_seg_common.h', C + 'vp9_seg_common.c']),
    ('common/vp9_tile_common.cs', 'vp9_tile_common', [C + 'vp9_tile_common.h', C + 'vp9_tile_common.c']),
    ('common/vp9_blockd.cs', 'vp9_blockd', [C + 'vp9_blockd.h', C + 'vp9_blockd.c']),
    ('common/vp9_frame_buffers.cs', 'vp9_frame_buffers', [C + 'vp9_frame_buffers.h', C + 'vp9_frame_buffers.c']),
    ('common/vp9_loopfilter.cs', 'vp9_loopfilter', [C + 'vp9_loopfilter.h', C + 'vp9_loopfilter.c']),
    ('common/vp9_ppflags.cs', 'vp9_ppflags', [C + 'vp9_ppflags.h']),
    ('common/vp9_onyxc_int.cs', 'vp9_onyxc_int', [C + 'vp9_onyxc_int.h']),
    ('common/vp9_alloccommon.cs', 'vp9_alloccommon', [C + 'vp9_alloccommon.h', C + 'vp9_alloccommon.c']),
    ('common/vp9_idct.cs', 'vp9_idct', [C + 'vp9_idct.h', C + 'vp9_idct.c']),
    ('common/vp9_mvref_common.cs', 'vp9_mvref_common', [C + 'vp9_mvref_common.h', C + 'vp9_mvref_common.c']),
    ('common/vp9_pred_common.cs', 'vp9_pred_common', [C + 'vp9_pred_common.h', C + 'vp9_pred_common.c']),
    ('common/vp9_quant_common.cs', 'vp9_quant_common', [C + 'vp9_quant_common.h', C + 'vp9_quant_common.c']),
    ('common/vp9_reconinter.cs', 'vp9_reconinter', [C + 'vp9_reconinter.h', C + 'vp9_reconinter.c']),
    ('common/vp9_reconintra.cs', 'vp9_reconintra', [C + 'vp9_reconintra.h', C + 'vp9_reconintra.c']),
    ('common/vp9_scan.cs', 'vp9_scan', [C + 'vp9_scan.h', C + 'vp9_scan.c']),
    ('common/vp9_thread_common.cs', 'vp9_thread_common', [C + 'vp9_thread_common.h', C + 'vp9_thread_common.c']),
]

D = 'vp9/decoder/'
DECODER = [
    ('decoder/vp9_dsubexp.cs', 'vp9_dsubexp', [D + 'vp9_dsubexp.h', D + 'vp9_dsubexp.c']),
    ('decoder/vp9_detokenize.cs', 'vp9_detokenize', [D + 'vp9_detokenize.h', D + 'vp9_detokenize.c']),
    ('decoder/vp9_decodemv.cs', 'vp9_decodemv', [D + 'vp9_decodemv.h', D + 'vp9_decodemv.c']),
    ('decoder/vp9_job_queue.cs', 'vp9_job_queue', [D + 'vp9_job_queue.h', D + 'vp9_job_queue.c']),
    ('decoder/vp9_decoder.cs', 'vp9_decoder', [D + 'vp9_decoder.h', D + 'vp9_decoder.c']),
    ('decoder/vp9_decodeframe.cs', 'vp9_decodeframe', [D + 'vp9_decodeframe.h', D + 'vp9_decodeframe.c']),
    ('vp9_iface_common.cs', 'vp9_iface_common', ['vp9/vp9_iface_common.h', 'vp9/vp9_iface_common.c']),
    ('vp9_dx_iface.cs', 'vp9_dx_iface', ['vp9/vp9_dx_iface.h', 'vp9/vp9_dx_iface.c']),
]

DSP_ENC = [
    ('vpx_dsp/bitwriter.cs', 'bitwriter', ['vpx_dsp/bitwriter.h', 'vpx_dsp/bitwriter.c']),
    ('vpx_dsp/bitwriter_buffer.cs', 'bitwriter_buffer', ['vpx_dsp/bitwriter_buffer.h', 'vpx_dsp/bitwriter_buffer.c']),
    ('vpx_dsp/fwd_txfm.cs', 'fwd_txfm', ['vpx_dsp/fwd_txfm.h', 'vpx_dsp/fwd_txfm.c']),
    ('vpx_dsp/quantize.cs', 'quantize_dsp', ['vpx_dsp/quantize.h', 'vpx_dsp/quantize.c']),
    ('vpx_dsp/avg.cs', 'avg', ['vpx_dsp/avg.c']),
    ('vpx_dsp/sad.cs', 'vpx_sad', ['vpx_dsp/sad.c']),
    ('vpx_dsp/subtract.cs', 'subtract', ['vpx_dsp/subtract.c']),
    ('vpx_dsp/sse.cs', 'sse', ['vpx_dsp/sse.c']),
    ('vpx_dsp/sum_squares.cs', 'sum_squares', ['vpx_dsp/sum_squares.c']),
    ('vpx_dsp/variance.cs', 'vpx_variance', ['vpx_dsp/variance.h', 'vpx_dsp/variance.c']),
    ('vpx_dsp/skin_detection.cs', 'skin_detection_dsp', ['vpx_dsp/skin_detection.h', 'vpx_dsp/skin_detection.c']),
    ('vpx_dsp/psnr.cs', 'psnr', ['vpx_dsp/psnr.h', 'vpx_dsp/psnr.c']),
]

E = 'vp9/encoder/'


def _e(name, header=True, c=True, cls=None):
    ins = ([E + name + '.h'] if header else []) + ([E + name + '.c'] if c else [])
    return ('encoder/' + name + '.cs', cls or name, ins)


# Header-only and type-owning files first, so their tables initialise first.
ENCODER = [
    _e('vp9_block', c=False),
    _e('vp9_firstpass_stats', c=False),
    _e('vp9_mbgraph', c=False),
    _e('vp9_temporal_filter', c=False),
    _e('vp9_firstpass', c=False),
    _e('vp9_job_queue', c=False, cls='vp9_job_queue_enc'),
    _e('vp9_partition_models', c=False),
    _e('vp9_cost'),
    _e('vp9_treewriter'),
    _e('vp9_dct', header=False),
    _e('vp9_quantize'),
    _e('vp9_subexp'),
    _e('vp9_encodemv'),
    _e('vp9_tokenize'),
    _e('vp9_segmentation'),
    _e('vp9_bitstream'),
    _e('vp9_context_tree'),
    _e('vp9_lookahead'),
    _e('vp9_extend'),
    _e('vp9_frame_scale', header=False),
    _e('vp9_resize'),
    _e('vp9_mcomp'),
    _e('vp9_rd'),
    _e('vp9_rdopt'),
    _e('vp9_encodemb'),
    _e('vp9_pickmode'),
    _e('vp9_picklpf'),
    _e('vp9_ratectrl'),
    _e('vp9_speed_features'),
    _e('vp9_aq_cyclicrefresh'),
    _e('vp9_noise_estimate'),
    _e('vp9_skin_detection'),
    _e('vp9_svc_layercontext'),
    _e('vp9_tpl_model'),
    _e('vp9_ext_ratectrl'),
    _e('vp9_ethread'),
    _e('vp9_multi_thread'),
    _e('vp9_encodeframe'),
    _e('vp9_encoder'),
    ('vp9_cx_iface.cs', 'vp9_cx_iface', ['vp9/vp9_cx_iface.h', 'vp9/vp9_cx_iface.c']),
]

GROUPS = {
    'api': API, 'dspdec': DSP_DEC, 'scale': SCALE, 'common': COMMON, 'decoder': DECODER,
    'dspenc': DSP_ENC, 'encoder': ENCODER,
}
GROUPS['dec'] = API + DSP_DEC + SCALE + COMMON + DECODER
GROUPS['enc'] = DSP_ENC + ENCODER
GROUPS['all'] = GROUPS['dec'] + GROUPS['enc']


def gen(pruned, reg, out_root, group, force):
    for out, cls, ins in GROUPS[group]:
        dst = os.path.join(out_root, out)
        if os.path.exists(dst) and not force:
            print('skip (exists) ' + out)
            continue
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        args = [sys.executable, '-I', os.path.join(HERE, 'c2cs.py'), 'tr', reg, dst, cls] + \
               [os.path.join(pruned, i) for i in ins]
        r = subprocess.run(args, capture_output=True, text=True)
        print(out + ': ' + ' '.join(l for l in r.stderr.splitlines() if 'TODO' in l or 'rror' in l))
        if r.returncode:
            print(r.stderr)


# Pruned and scanned for their macros, types and declarations (c2cs.py scan), but
# not translated: vpx_ports and vpx_mem are hand-written in C#, the rtcd .c files
# only fill the function tables, and the rest is threading, timing and debug code
# the port leaves out.
SCAN_ONLY = [
    'vp9/common/vp9_rtcd.c', 'vpx_dsp/vpx_dsp_common.h', 'vpx_dsp/vpx_dsp_rtcd.c',
    'vpx_mem/vpx_mem.c', 'vpx_mem/vpx_mem.h', 'vpx_ports/arm.h', 'vpx_ports/arm_cpudetect.h',
    'vpx_ports/asmdefs_mmi.h', 'vpx_ports/bitops.h', 'vpx_ports/compiler_attributes.h',
    'vpx_ports/emmintrin_compat.h', 'vpx_ports/loongarch.h', 'vpx_ports/mem.h', 'vpx_ports/mem_ops.h',
    'vpx_ports/mem_ops_aligned.h', 'vpx_ports/mips.h', 'vpx_ports/ppc.h', 'vpx_ports/static_assert.h',
    'vpx_ports/system_state.h', 'vpx_ports/vpx_once.h', 'vpx_ports/vpx_timer.h', 'vpx_ports/x86.h',
    'vpx_scale/vpx_scale_rtcd.c', 'vpx_util/endian_inl.h', 'vpx_util/loongson_intrinsics.h',
    'vpx_util/vpx_atomics.h', 'vpx_util/vpx_debug_util.c', 'vpx_util/vpx_debug_util.h',
    'vpx_util/vpx_pthread.h', 'vpx_util/vpx_write_yuv_frame.c', 'vpx_util/vpx_write_yuv_frame.h',
]


def sources():
    """Every libvpx file the port reads, in a stable order."""
    files = set(SCAN_ONLY)
    for entries in GROUPS.values():
        for out, cls, ins in entries:
            files.update(ins)
    return sorted(files)


def all_classes():
    res = []
    for g in ('api', 'dspdec', 'scale', 'common', 'decoder', 'dspenc', 'encoder'):
        for out, cls, ins in GROUPS[g]:
            res.append(cls)
    return res


ARRAY_HEADER = '''//-----------------------------------------------------------------------------
// Filename: inline_arrays.cs
//
// Description: Generic fixed-length inline arrays, the C# form of C arrays of
// structs and of multi-dimensional arrays inside structs (C# fixed buffers
// only hold primitives and only one dimension). Nested, they keep C's
// indexing: uint8_t x[4][6][3] -> A4<A6<A3<byte>>> x, and s->x[a][b][c].
// The layout is the C layout (contiguous, row-major), so &s->x[a][b][0] is a
// plain pointer to the row.
//
// Arrays of pointers (C# does not allow pointer types as generic arguments
// or inline array elements) are P<N><T>: N T* fields with a ref indexer, so
// s->planes[i] reads and assigns a T* as in C.
//
// Generated by refharness/tools/port.py arrays; add lengths there.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace SIPSorcery.%s;

''' % CODEC
A_SIZES = list(range(1, 65)) + [65, 66, 68, 72, 80, 81, 88, 96, 100, 120, 128, 130, 135, 144, 160,
                                192, 200, 252, 255, 256, 257, 288, 320, 384, 512, 576, 1024,
                                1056, 2048, 4096, 32767]
P_SIZES = list(range(2, 17)) + [25, 32, 64]


def pointer_arrays(lines):
    for n in P_SIZES:
        fields = ', '.join('e%d' % i for i in range(n))
        lines.append('internal unsafe struct P%d<T> where T : unmanaged' % n)
        lines.append('{')
        lines.append('    private T* %s;' % fields)
        lines.append('    public ref T* this[int i] { [MethodImpl(MethodImplOptions.AggressiveInlining)] get { Debug.Assert((uint)i < %d); fixed (T** p = &e0) return ref p[i]; } }' % n)
        lines.append('}')
        lines.append('')


def arrays(out):
    lines = [ARRAY_HEADER]
    for n in A_SIZES:
        lines.append('[InlineArray(%d)] internal struct A%d<T> where T : unmanaged { private T _e; }' % (n, n))
    lines.append('')
    pointer_arrays(lines)
    open(out, 'w', encoding='utf-8', newline='\n').write('\n'.join(lines))


NS_ARRAY_HEADER = '''//-----------------------------------------------------------------------------
// Filename: inline_arrays.cs
//
// Description: The netstandard2.1 build's form of vpx_ports/inline_arrays.cs.
// The generic arrays A<N><T> are N T's, as there, but not [InlineArray]s:
// inline arrays are a .NET 8 runtime feature, and a runtime without it (Unity's
// Mono, which loads this build) would lay such a struct out as one element.
// Here A<N><T> is made of power-of-two blocks of T (B1<T> holds one T, B2<T> two
// B1<T>s, and so on), so it holds exactly N T's, contiguous, and an indexer
// gives a ref to element i as the inline array's element access does.
//
// The pointer arrays P<N><T> are as in vpx_ports/inline_arrays.cs, which need
// nothing from the runtime.
//
// Generated by refharness/tools/port.py arrays-netstandard, from the same
// lengths as port.py arrays.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 04 Dec 2026  Claude          Created, for the netstandard2.1 build.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

namespace SIPSorcery.VP9;

'''


def arrays_netstandard(out):
    """netstandard/inline_arrays.cs: A<N><T> without the runtime's inline arrays."""
    lines = [NS_ARRAY_HEADER]
    top = 1
    while top * 2 <= max(A_SIZES):
        top *= 2
    lines.append('internal struct B1<T> where T : unmanaged { private T _0; }')
    b = 2
    while b <= top:
        lines.append('internal struct B%d<T> where T : unmanaged { private B%d<T> _0, _1; }' % (b, b // 2))
        b *= 2
    lines.append('')
    for n in A_SIZES:
        blocks = []
        b = top
        while b >= 1:
            if n & b:
                blocks.append('B%d<T> _%d;' % (b, len(blocks)))
            b //= 2
        lines.append('internal struct A%d<T> where T : unmanaged' % n)
        lines.append('{')
        lines.append('    private %s' % ' private '.join(blocks))
        lines.append('    [UnscopedRef] public readonly ref T this[int i] { [MethodImpl(MethodImplOptions.AggressiveInlining)] get '
                     '{ Debug.Assert((uint)i < %d); return ref Unsafe.Add(ref Unsafe.As<A%d<T>, T>(ref Unsafe.AsRef(in this)), i); } }'
                     % (n, n))
        lines.append('}')
        lines.append('')
    pointer_arrays(lines)
    open(out, 'w', encoding='utf-8', newline='\n').write('\n'.join(lines))


if __name__ == '__main__':
    if sys.argv[1] == 'gen':
        gen(sys.argv[2], sys.argv[3], sys.argv[4], sys.argv[5], '--force' in sys.argv)
    elif sys.argv[1] == 'usings':
        for c in all_classes():
            print('global using static SIPSorcery.VP9.%s;' % c)
    elif sys.argv[1] == 'arrays':
        arrays(sys.argv[2])
    elif sys.argv[1] == 'arrays-netstandard':
        arrays_netstandard(sys.argv[2])
    elif sys.argv[1] == 'sources':
        for f in sources():
            print(f)
