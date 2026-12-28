#!/usr/bin/env python3
"""port_vp8.py - which pruned libvpx files make up which SIPSorcery.VP8 .cs file.

The VP9 port's port.py (../../libvpx-vp9-dotnet-port/refharness/tools) with VP8's
tables in place of its own; the commands are the same:

  port_vp8.py gen <pruned_dir> <registry.json> <src/Codecs/SIPSorcery.VP8> all --force
  port_vp8.py usings | arrays <inline_arrays.cs> | sources
"""
import os
import sys

os.environ['PORT_CODEC'] = 'VP8'
VP9_TOOLS = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..',
                                         'libvpx-vp9-dotnet-port', 'refharness', 'tools'))
sys.path.insert(0, VP9_TOOLS)
import port  # noqa: E402

API = [e for e in port.API if e[1] != 'vpx_thread']
SCALE = port.SCALE
DSP = [e for e in port.DSP_DEC + port.DSP_ENC
       if e[1] in ('intrapred', 'vpx_sad', 'subtract', 'sse', 'sum_squares', 'vpx_variance', 'skin_detection_dsp',
                   'psnr', 'prob', 'bitwriter')]


def pair(folder, names, cdir):
    res = []
    for n in names:
        cls = n.split(':')[1] if ':' in n else n
        n = n.split(':')[0]
        ins = [cdir + n + x for x in ('.h', '.c') if os.path.exists(os.path.join(LIBVPX, cdir + n + x))]
        res.append(('%s/%s.cs' % (folder, n), cls, ins))
    return res


# Only used to tell which of x.h and x.c exist.
LIBVPX = os.environ.get('LIBVPX_DIR', 'C:/dev/libvpx')

# Class names that would hide a type or another class's name get a suffix.
COMMON = pair('common', [
    'common:vp8_common', 'ppflags', 'mv', 'treecoder', 'header', 'coefupdateprobs', 'default_coef_probs:default_coef_probs_h',
    'entropy', 'vp8_entropymodedata', 'entropymv', 'entropymode', 'blockd', 'modecont', 'filter', 'quant_common', 'loopfilter',
    'onyxd', 'onyx', 'onyxc_int', 'alloccommon', 'extend', 'findnearmv', 'dequantize',
    'idct_blk', 'idctllm', 'invtrans', 'loopfilter_filters', 'vp8_loopfilter', 'mbpitch',
    'reconinter', 'reconintra', 'reconintra4x4', 'setupintrarecon', 'swapyv12buffer',
    'systemdependent', 'vp8_skin_detection'], 'vp8/common/')
COMMON.append(('common/systemdependent_c.cs', 'systemdependent_c', ['vp8/common/generic/systemdependent.c']))
DECODER = pair('decoder', ['dboolhuff', 'treereader', 'ec_types', 'onyxd_int', 'decodemv', 'detokenize', 'decodeframe',
                           'onyxd_if', 'decoderthreading'], 'vp8/decoder/')
DECODER.append(('vp8_dx_iface.cs', 'vp8_dx_iface', ['vp8/vp8_dx_iface.c']))
ENCODER = pair('encoder', [
    'boolhuff', 'treewriter', 'tokenize', 'dct_value_cost:dct_value_cost_h', 'dct_value_tokens:dct_value_tokens_h', 'defaultcoefcounts',
    'block', 'lookahead', 'mcomp', 'firstpass_h', 'onyx_int', 'bitstream', 'copy_c', 'dct', 'encodeintra', 'encodemb', 'encodemv',
    'ethreading', 'encodeframe', 'modecosts', 'quantize:quantize_h', 'vp8_quantize', 'segmentation', 'pickinter', 'picklpf', 'ratectrl',
    'rdopt', 'onyx_if'], 'vp8/encoder/')
ENCODER = [e for e in ENCODER if e[2]]
# firstpass.h is only declarations and types; firstpass.c isn't in the realtime build.
ENCODER.insert(0, ('encoder/firstpass.cs', 'firstpass', ['vp8/encoder/firstpass.h']))
ENCODER.append(('vp8_cx_iface.cs', 'vp8_cx_iface', ['vp8/vp8_cx_iface.c']))

# The inline array lengths VP8's structs and tables use.
port.A_SIZES = [1, 2, 3, 4, 5, 6, 8, 9, 10, 11, 12, 16, 25, 64, 128, 252, 512, 2047, 2048]
port.P_SIZES = [2, 3, 4, 9, 32]

ORDER = ('api', 'dsp', 'scale', 'common', 'decoder', 'encoder')
port.GROUPS = {'api': API, 'dsp': DSP, 'scale': SCALE, 'common': COMMON, 'decoder': DECODER, 'encoder': ENCODER}
port.GROUPS['all'] = sum((port.GROUPS[g] for g in ORDER), [])

port.SCAN_ONLY = [f for f in port.SCAN_ONLY if not f.startswith('vp9/')] + [
    'vpx_util/vpx_thread.h', 'vpx_dsp/txfm_common.h', 'vpx_dsp/vpx_filter.h',
    'vp8/common/threading.h', 'vp8/common/postproc.h', 'vp8/encoder/denoising.h',
    'vp8/encoder/mr_dissim.h', 'vp8/encoder/temporal_filter.h', 'vp8/decoder/error_concealment.h',
]


def main():
    cmd = sys.argv[1]
    if cmd == 'gen':
        port.gen(sys.argv[2], sys.argv[3], sys.argv[4], sys.argv[5], '--force' in sys.argv)
    elif cmd == 'usings':
        for out, cls, ins in port.GROUPS['all']:
            print('global using static SIPSorcery.VP8.%s;' % cls)
    elif cmd == 'arrays':
        port.arrays(sys.argv[2])
    elif cmd == 'sources':
        for f in port.sources():
            print(f)


if __name__ == '__main__':
    main()
