#!/usr/bin/env python3
"""patches_vp8.py - the hand fixes applied on top of c2cs.py's VP8 output, kept as a
script so a regeneration reproduces the C# exactly (run by regen_vp8.py, from
src/Codecs/SIPSorcery.VP8). The VP9 port's patches.py explains the general ones, which
this file reuses.

  pre    before cmacros.py and fixerr.py: what C has and C# has no form for
  post   after them: what reads or runs better than the mechanical fix
"""
import os
import re
import sys

VP9_TOOLS = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..',
                                         'libvpx-vp9-dotnet-port', 'refharness', 'tools'))
sys.path.insert(0, VP9_TOOLS)
import patches  # noqa: E402
from patches import read, write, sub, resub, append, all_cs as _all_cs, fnarr  # noqa: E402

# Hand-written, from the VP9 port's; never regenerated.
HAND_OWNED = ['vpx/vpx_codec.cs']


def all_cs():
    return [f for f in _all_cs() if not f.startswith(('old', 'simd')) and os.path.dirname(f)
            or os.path.basename(f) in ('vp8_dx_iface.cs', 'vp8_cx_iface.cs')]


patches.all_cs = all_cs


def generic():
    for f in all_cs():
        s = read(f)
        # C's adjacent string literals ("a" "b") are one literal.
        s2 = re.sub(r'"([ \t]*\n[ \t]*)"', lambda m: '" +' + m.group(1) + '"', s)
        s2 = re.sub(r'Debug\.Assert\(0 && ("[^"]*")\)', r'Debug.Assert(false, \1)', s2)
        # (*fp)(args): C's explicit dereference of a function pointer.
        s2 = re.sub(r'\(\*\(?(\w+(?:->|\.)[\w.>-]+?)\)?\)\(', r'\1(', s2)
        # memset(&(array), ...): vp8_zero's, where C# holds the array as a stackalloc
        # pointer or a fixed buffer, whose name is already its address.
        fixed = set()
        for g in all_cs():
            fixed.update(re.findall(r'public fixed \w+ (\w+)\[', read(g) if g != f else s2)) if 'memset(&(' in s2 else None

        def rep(m):
            e = m.group(1).strip()
            name = re.search(r'(\w+)$', e).group(1)
            local = re.search(r'\*+ (?:\w+ = [^;]*; *\w+\* )?' + name + r' = stackalloc', s2)
            return 'memset(%s,' % e if (local and e == name) or (e != name and name in fixed) else 'memset(&%s,' % e
        s2 = re.sub(r'memset\(&\(([^()]*)\),', rep, s2)
        if s2 != s:
            write(f, s2)


def api():
    patches.dec_api_image()
    note = ('    // VPX_CTRL_USE_TYPE(...) declarations (typed vpx_codec_control_ wrappers per\n'
            '    // control id) are not ported; callers use vpx_codec_control_(ctx, id, (nint)arg).\n')
    patches.dec_api_ctrl(note)
    append('vpx/vpx_codec_internal.cs', '''
// C: the opaque struct vpx_codec_alg_priv; each codec interface defines its
// own (vp8_dx_alg_priv, vp8_cx_alg_priv) and the API layer only passes it on.
internal struct vpx_codec_alg_priv
{
}
''')
    # PSNR_STATS is a typedef of the anonymous struct vpx_psnr_pkt inside vpx_codec_cx_pkt.
    sub('TypeAliases.cs', '= vpx_psnr_pkt;', '= SIPSorcery.VP8.vpx_codec_cx_pkt_t_data_psnr;', optional=True)


def aliases():
    # typedefs of structs libvpx never defines, and uint8_t (*)[NUM_CTX][NUM_PROBAS]
    sub('TypeAliases.cs', 'ProbaArray = byte*;', 'ProbaArray = SIPSorcery.VP8.A3<SIPSorcery.VP8.A11<byte>>*;')
    resub('TypeAliases.cs', r'global using c_bool_\w+ = \w+;\n', '')


def dsp():
    patches.dec_dsp_shared()


def common():
    fn = r'(?:dc_pred|pred)'
    fnarr(['common/reconintra.cs'], 'common/reconintra.cs',
          '''    private static readonly A2<intra_pred_fn>* pred = Tab.Zeroed<A2<intra_pred_fn>>(4);
    private static readonly A2<A2<intra_pred_fn>>* dc_pred = Tab.Zeroed<A2<A2<intra_pred_fn>>>(2);''',
          '''    // intra_pred_fn pred[4][NUM_SIZES], dc_pred[2][2][NUM_SIZES] (stored as nint).
    private static readonly A2<nint>* pred = Tab.Zeroed<A2<nint>>(4);
    private static readonly A2<A2<nint>>* dc_pred = Tab.Zeroed<A2<A2<nint>>>(2);''', fn, 'intra_pred_fn')
    fnarr(['common/reconintra4x4.cs'], 'common/reconintra4x4.cs',
          '    private static readonly intra_pred_fn* pred = Tab.Zeroed<intra_pred_fn>(10);',
          '    private static readonly nint* pred = Tab.Zeroed<nint>(10);   // intra_pred_fn pred[10] (stored as nint)',
          'pred', 'intra_pred_fn')
    for f in ('common/reconintra.cs', 'common/reconintra4x4.cs'):
        resub(f, r'(\bfn = )((?:dc_)?pred(?:\[[^\[\]]*\])+);', r'\1(intra_pred_fn)\2;', must=False)


def decoder():
    # uint8_t decrypted[sizeof(VP8_BD_VALUE) + 1]: 64-bit.
    sub('decoder/dboolhuff.cs', 'VPXMIN((1 * sizeof(byte)), bytes_left)', 'VPXMIN((size_t)(sizeof(VP8_BD_VALUE) + 1), bytes_left)')


    # (VP8_BD_VALUE)*bufptr: C# reads the cast as a multiplication.
    sub('decoder/dboolhuff.cs', '(VP8_BD_VALUE)*bufptr', '(VP8_BD_VALUE)(*bufptr)')


def iface(f, codec, struct, vtable):
    s = read(f)
    s = re.sub(r'\bvpx_codec_alg_priv_t\b', struct, s)
    s = s.replace('internal unsafe struct vpx_codec_alg_priv\n',
                  '// C: struct vpx_codec_alg_priv (each codec interface defines its own).\ninternal unsafe struct %s\n' % struct)
    s = re.sub(r'(?<!struct )\bvpx_codec_alg_priv\b', struct, s)
    s = re.sub(r'\bvpx_codec_alg_priv_pkt_list', struct + '_pkt_list', s)
    s = re.sub(r'(p\[\d+\]\.fn) = (\w+);',
               lambda m: '%s = %s;' % (m.group(1), 'null' if m.group(2) == 'null' else 'ctrl(&%s)' % m.group(2)), s)
    a = s.index('    internal static vpx_codec_iface_t* %s()' % codec)
    b = s.index('\n', s.index('new vpx_codec_iface {', a)) + 1
    s = s[:a] + ('''    private static vpx_codec_control_fn_t ctrl(delegate*<%(st)s*, va_list, vpx_codec_err_t> f) => (vpx_codec_control_fn_t)(void*)f;

    // In native memory, so its address can be given out.
    private static readonly vpx_codec_iface_t* %(c)s_algo = make_%(c)s();

    internal static vpx_codec_iface_t* %(c)s() { return %(c)s_algo; }

    // CODEC_INTERFACE(%(c)s) = { ... }
    private static vpx_codec_iface_t* make_%(c)s()
    {
        vpx_codec_iface_t* iface = Tab.Zeroed<vpx_codec_iface_t>(1);
''' % {'c': codec, 'st': struct}) + ''.join('        iface->%s;\n' % l for l in vtable) + '        return iface;\n    }\n' + s[b:]
    write(f, s)


def fn(field, typ, struct, args, name):
    return '%s = (%s)(void*)(delegate*<%s*, %s>)&%s' % (field, typ, struct, args, name)


def dx():
    f, t = 'vp8_dx_iface.cs', 'vp8_dx_alg_priv'
    iface(f, 'vpx_codec_vp8_dx', t, [
        'name = cstr("WebM Project VP8 Decoder")',   # VERSION_STRING is empty
        'abi_version = VPX_CODEC_INTERNAL_ABI_VERSION',
        'caps = VPX_CODEC_CAP_DECODER | VPX_CODEC_CAP_INPUT_FRAGMENTS',
        'init = &vp8_init',
        fn('destroy', 'vpx_codec_destroy_fn_t', t, 'vpx_codec_err_t', 'vp8_destroy'),
        'ctrl_maps = vp8_ctf_maps',
        'dec.peek_si = &vp8_peek_si',
        fn('dec.get_si', 'vpx_codec_get_si_fn_t', t, 'vpx_codec_stream_info_t*, vpx_codec_err_t', 'vp8_get_si'),
        fn('dec.decode', 'vpx_codec_decode_fn_t', t, 'uint8_t*, uint, void*, vpx_codec_err_t', 'vp8_decode'),
        fn('dec.get_frame', 'vpx_codec_get_frame_fn_t', t, 'vpx_codec_iter_t*, vpx_image_t*', 'vp8_get_frame'),
    ])


def cx():
    f, t = 'vp8_cx_iface.cs', 'vp8_cx_alg_priv'
    s = read(f)
    ints = ('VP8E_SET_CPUUSED', 'VP8E_SET_TUNING', 'VP8E_SET_TOKEN_PARTITIONS')
    # CAST(id, args) is the va_arg of the type vp8cx.h's VPX_CTRL_USE_TYPE(id, type) gives.
    s = re.sub(r'\b([A-Z0-9_]+)__value\(\s*args\)', lambda m: '((%s)args)' % ('int' if m.group(1) in ints else 'uint'), s)
    # vpx_codec_pkt_list_init(m): a comma expression in C.
    s = re.sub(r'\(&ctx->pkt_list\)->alloc\.head\.cnt = 0, *\n( *)\(&ctx->pkt_list\)->alloc\.head\.max = [^;]*;',
               lambda m: 'ctx->pkt_list.alloc.head.cnt = 0;\n%sctx->pkt_list.alloc.head.max = 64;   // vpx_codec_pkt_list_init: NELEMENTS(alloc.pkts)' % m.group(1), s)
    write(f, s)
    iface(f, 'vpx_codec_vp8_cx', t, [
        'name = cstr("WebM Project VP8 Encoder")',
        'abi_version = VPX_CODEC_INTERNAL_ABI_VERSION',
        'caps = VPX_CODEC_CAP_ENCODER | VPX_CODEC_CAP_PSNR | VPX_CODEC_CAP_OUTPUT_PARTITION',
        'init = &vp8e_init',
        fn('destroy', 'vpx_codec_destroy_fn_t', t, 'vpx_codec_err_t', 'vp8e_destroy'),
        'ctrl_maps = vp8e_ctf_maps',
        'enc.cfg_map_count = 1',
        'enc.cfg_maps = vp8e_usage_cfg_map',
        fn('enc.encode', 'vpx_codec_encode_fn_t', t, 'vpx_image_t*, vpx_codec_pts_t, uint, vpx_enc_frame_flags_t, vpx_enc_deadline_t, vpx_codec_err_t', 'vp8e_encode'),
        fn('enc.get_cx_data', 'vpx_codec_get_cx_data_fn_t', t, 'vpx_codec_iter_t*, vpx_codec_cx_pkt_t*', 'vp8e_get_cxdata'),
        fn('enc.cfg_set', 'vpx_codec_enc_config_set_fn_t', t, 'vpx_codec_enc_cfg_t*, vpx_codec_err_t', 'vp8e_set_config'),
        fn('enc.get_preview', 'vpx_codec_get_preview_frame_fn_t', t, 'vpx_image_t*', 'vp8e_get_preview'),
        'enc.mr_get_mem_loc = &vp8e_mr_alloc_mem',
    ])


def encoder():
    # fractional_mv_step_fp vp8_find_best_...: declarations of functions, by their typedef.
    resub('encoder/mcomp.cs', r'\n    internal static delegate\*<[^;]*> vp8_\w+;', '')
    # sizeof of the anonymous struct array rd_costs.mvcosts: int mvcosts[2][MVvals + 1].
    resub('encoder/ratectrl.cs', r'sizeof\(\s*cpi->rd_costs\.mvcosts\)', '(2 * (MVvals + 1) * sizeof(int))')
    # struct { ... } bmi[16]: c2cs keeps an anonymous struct's type but not its length.
    sub('encoder/block.cs', '    public PARTITION_INFO_bmi bmi;', '    public A16<PARTITION_INFO_bmi> bmi;')
    # bc is an array: cpi->bc->pos is its first element's.
    resub('encoder/bitstream.cs', r'cpi->bc->', 'cpi->bc[0].')
    sub('encoder/onyx_if.cs', '(CONFIG_REALTIME_ONLY ? 1 : 25)', '1', cnt=2)
    sub('encoder/lookahead.cs', '(CONFIG_REALTIME_ONLY ? 1 : 25)', '1', cnt=2)
    sub('encoder/modecosts.cs', 'rd_costs_struct* rd_costs', 'VP8_COMP_rd_costs* rd_costs')
    # C falls through from one mode's case to the next's.
    for f in ('encoder/pickinter.cs', 'encoder/rdopt.cs'):
        resub(f, r'( *)// fall through\n\n( *)case (\w+):', r'\1goto case \3;   // C falls through\n\n\2case \3:')
    # int (*mbmode_cost)[MB_MODE_COUNT] and the like: c2cs reads a pointer-to-array
    # field as a plain pointer.
    for old, new in (('int* mbmode_cost;', 'A10<int>* mbmode_cost;   // int (*)[MB_MODE_COUNT]'),
                     ('int* intra_uv_mode_cost;', 'A10<int>* intra_uv_mode_cost;   // int (*)[MB_MODE_COUNT]'),
                     ('int* bmode_costs;', 'A10<A10<int>>* bmode_costs;   // int (*)[10][10]'),
                     ('int* token_costs;', 'A8<A3<A12<int>>>* token_costs;   // int (*)[COEF_BANDS][PREV_COEF_CONTEXTS][MAX_ENTROPY_TOKENS]')):
        sub('encoder/block.cs', '    public ' + old, '    public ' + new)
    # Casts to a pointer to an array, which c2cs has no form for.
    sub('encoder/bitstream.cs', '( uint(*)[MAX_ENTROPY_TOKENS])x->coef_counts[i][j];', '(A12<uint>*)&x->coef_counts[i][j];')
    sub('encoder/bitstream.cs', 'probs = default_coef_counts[i][j];', 'probs = (A12<uint>*)&default_coef_counts[i][j];')
    sub('encoder/rdopt.cs', '( vp8_prob(*)[8][3][11])l->coef_probs);', '(A8<A3<A11<vp8_prob>>>*)&l->coef_probs);')


def threads(pruned):
    """On the pruned C, before the scan: vpx_ports/threading.cs has the thread calls as
    functions; what is left is the thread function's type and the processor count."""
    def edit(f, pairs):
        f = os.path.join(pruned, f)
        s = open(f, encoding='utf-8').read()
        for old, new, cnt in pairs:
            s, n = re.subn(old, new, s, flags=re.S)
            assert n == cnt, (f, old, n)
        open(f, 'w', encoding='utf-8', newline='\n').write(s)
    edit('vp8/encoder/ethreading.c', [(r'static THREADFN ', 'static void *', 2), (r'THREAD_EXIT_SUCCESS', 'NULL', 2)])
    edit('vp8/encoder/encodeframe.c', [(r'sizeof\(\*cpi->mt_current_mb_col\)', 'sizeof(vpx_atomic_int)', 1),
                                       (r'rightmost_col = VPX_ATOMIC_INIT\(([^;]*)\);', r'rightmost_col;\n  rightmost_col.value = \1;', 1)])
    # The caller caps the threads at the processor count. Here a cap would make the
    # stream depend on the machine for a given setting, which the tests rely on it not doing.
    edit('vp8/common/generic/systemdependent.c', [
        (r'(static int get_cpu_count\(void\) \{\n).*?\n\}', r'\1  return 64;\n}', 1),
        (r'typedef void\(WINAPI \*PGNSI\)\(LPSYSTEM_INFO\);\n', '', 1)])


def pre():
    generic()
    aliases()
    api()
    dsp()
    common()
    decoder()
    dx()
    encoder()
    cx()


def post():
    patches.addr_fixed()
