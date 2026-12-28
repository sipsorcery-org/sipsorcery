#!/usr/bin/env python3
"""port_av1.py - which pruned libaom files make up which SIPSorcery.AV1 .cs file.

The VP9 port's port.py (../../libvpx-vp9-dotnet-port/refharness/tools) with the AV1
decoder's tables in place of its own; the commands are the same:

  port_av1.py gen <pruned_dir> <registry.json> <src/Codecs/SIPSorcery.AV1/Decoder> all --force
  port_av1.py usings <registry.json> | arrays <inline_arrays.cs> | sources
"""
import json
import os
import re
import sys

os.environ['PORT_CODEC'] = 'AV1'
VP9_TOOLS = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..',
                                         'libvpx-vp9-dotnet-port', 'refharness', 'tools'))
sys.path.insert(0, VP9_TOOLS)
import port  # noqa: E402

LIBAOM = os.environ.get('LIBAOM_DIR', 'C:/dev/aom')   # only used to tell which of x.h and x.c exist


def pair(folder, names, hdir, cdir=None):
    """x.h then x.c into one class. A class is named after its file, with _c where that
    name is taken (a function or struct of the same name, or another class's): name:class."""
    res = []
    for n in names:
        n, _, cls = n.partition(':')
        ins = [d + n + x for d, x in ((hdir, '.h'), (cdir or hdir, '.c')) if os.path.exists(os.path.join(LIBAOM, d + n + x))]
        if not ins:
            raise SystemExit('port_av1.py: no libaom file for ' + n)
        res.append(('%s/%s.cs' % (folder, n), cls or n, ins))
    return res


API = pair('aom', ['aom_codec', 'aom_image:aom_image_c', 'aom_frame_buffer', 'aom_decoder', 'aom_integer'], 'aom/', 'aom/src/') + [
    ('aom/aom_codec_internal.cs', 'aom_codec_internal', ['aom/internal/aom_codec_internal.h']),
    ('aom/aom_image_internal.cs', 'aom_image_internal', ['aom/internal/aom_image_internal.h']),
    ('aom/aom.cs', 'aom_h', ['aom/aom.h']),
    ('aom/aomdx.cs', 'aomdx', ['aom/aomdx.h']),
]
UTIL = pair('aom_util', ['aom_thread'], 'aom_util/')
DSP = pair('aom_dsp', ['aom_dsp_common', 'prob', 'entcode', 'bitreader', 'entdec', 'binary_codes_reader', 'bitreader_buffer', 'recenter', 'blend',
                       'blend_a64_hmask', 'blend_a64_mask', 'blend_a64_vmask', 'aom_filter', 'aom_convolve', 'odintrin', 'grain_params',
                       'txfm_common', 'intrapred_common', 'intrapred', 'loopfilter:loopfilter_dsp'], 'aom_dsp/')
SCALE = pair('aom_scale', ['yv12config', 'yv12extend'], 'aom_scale/', 'aom_scale/generic/')
COMMON = pair('common', [
    'enums', 'common:common_h', 'common_data', 'mv', 'filter', 'scale', 'seg_common', 'entropy', 'entropymv', 'entropymode', 'token_cdfs',
    'timing', 'frame_buffers', 'quant_common', 'blockd', 'av1_loopfilter', 'cdef_block', 'cdef', 'convolve', 'restoration', 'av1_common_int',
    'alloccommon', 'av1_txfm', 'av1_inv_txfm1d', 'av1_inv_txfm1d_cfg', 'av1_inv_txfm2d', 'idct', 'cfl', 'mvref_common', 'obu_util', 'obmc',
    'pred_common', 'warped_motion', 'reconinter', 'reconintra', 'resize', 'scan', 'thread_common', 'tile_common', 'txb_common'], 'av1/common/')
DECODER = pair('decoder', ['dthread', 'grain_synthesis', 'decoder', 'detokenize', 'decodetxb', 'decodemv', 'decodeframe', 'obu'], 'av1/decoder/')
DECODER.append(('av1_dx_iface.cs', 'av1_dx_iface', ['av1/av1_iface_common.h', 'av1/av1_dx_iface.c']))

ORDER = ('api', 'util', 'dsp', 'scale', 'common', 'decoder')
port.GROUPS = {'api': API, 'util': UTIL, 'dsp': DSP, 'scale': SCALE, 'common': COMMON, 'decoder': DECODER}
port.GROUPS['all'] = sum((port.GROUPS[g] for g in ORDER), [])

# Read for their types and macros. aom_mem and aom_ports are hand-written in C#.
port.SCAN_ONLY = ['aom_dsp/bitwriter_buffer.h', 'aom_mem/aom_mem.h', 'aom_ports/bitops.h', 'aom_ports/mem.h', 'aom_ports/mem_ops.h',
                  'aom_ports/aom_timer.h', 'aom_util/aom_pthread.h', 'aom_dsp/flow_estimation/flow_estimation.h', 'aom_util/debug_util.h', 'aom_util/endian_inl.h']


def array_sizes(root):
    """The inline array lengths the generated and the hand-written files use."""
    a, p = set(), set()
    for d, _, fs in os.walk(root):
        for f in fs:
            if f.endswith('.cs') and f != 'inline_arrays.cs':
                s = open(os.path.join(d, f), encoding='utf-8').read()
                a.update(int(x) for x in re.findall(r'\bA(\d+)<', s))
                p.update(int(x) for x in re.findall(r'\bP(\d+)<', s))
    port.A_SIZES, port.P_SIZES = sorted(a), sorted(p)


def main():
    cmd = sys.argv[1]
    if cmd == 'gen':
        port.gen(sys.argv[2], sys.argv[3], sys.argv[4], sys.argv[5], '--force' in sys.argv)
    elif cmd == 'usings':
        reg = json.load(open(sys.argv[2]))
        taken = set(reg['funcs']) | set(reg['structs']) | set(reg['typedefs']) | set(reg['consts']) | set(reg['globals'])
        for out, cls, ins in port.GROUPS['all']:
            if cls in taken:
                raise SystemExit('port_av1.py: the class name %s is taken' % cls)
            print('global using static SIPSorcery.AV1.%s;' % cls)
    elif cmd == 'arrays':
        array_sizes(os.path.dirname(os.path.dirname(os.path.abspath(sys.argv[2]))))
        port.arrays(sys.argv[2])
    elif cmd == 'sources':
        for f in port.sources():
            print(f)


if __name__ == '__main__':
    main()
