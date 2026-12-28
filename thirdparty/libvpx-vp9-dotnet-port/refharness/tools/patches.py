#!/usr/bin/env python3
"""patches.py - the hand fixes applied on top of c2cs.py output, kept as a script
so a regeneration reproduces the C# exactly (run from src/Codecs/SIPSorcery.VP9).

The decoder pipeline (tools/regen.sh runs it):
  port.py gen ... dec --force    (except the HAND_OWNED files below)
  patches.py dec_pre             fixes on the raw translation
  cmacros.py <files>             CHECK_MEM_ERROR, setjmp -> try/catch
  fixerr.py <csproj>             compiler-error-driven C -> C# typing fixes
  patches.py dec_post            fixes that read better after fixerr

Each fix says why; anything C-semantic (not just C# syntax) is called out.
"""
import glob
import os
import re
import sys

# Files that are hand-ported (from a first translation) and never regenerated.
HAND_OWNED = ['vp9_dx_iface.cs', 'vpx/vpx_codec.cs']


def read(f):
    return open(f, encoding='utf-8').read()


def write(f, s):
    open(f, 'w', encoding='utf-8', newline='\n').write(s)


def sub(f, old, new, cnt=1, optional=False):
    s = read(f)
    if old not in s:
        if optional:
            return
        raise SystemExit('patch failed in %s: %r' % (f, old[:100]))
    write(f, s.replace(old, new, cnt))


def resub(f, pat, rep, flags=0, count=0, must=True):
    s = read(f)
    s2 = re.sub(pat, rep, s, count=count, flags=flags)
    if must and s2 == s:
        raise SystemExit('regex patch failed in %s: %r' % (f, pat[:100]))
    write(f, s2)


def append(f, text):
    with open(f, 'a', encoding='utf-8', newline='\n') as fh:
        fh.write(text)


def all_cs():
    return [f for f in glob.glob('**/*.cs', recursive=True) if not f.startswith(('bin', 'obj'))]


def fnarr(files, decl_file, decl_old, decl_new, name_re, fntype):
    """C arrays of function pointers: C# can't put a function pointer type in
    an inline array (it isn't a valid generic argument), so they are stored
    as nint and cast back at each call."""
    sub(decl_file, decl_old, decl_new)
    for f in files:
        s = read(f)
        idx = r'(?:\[[^\[\]]*\])+'
        # assignment of a function: X[..] = func;
        s = re.sub(r'(' + name_re + idx + r')\s*=\s*([A-Za-z_]\w*)\s*;',
                   lambda m: '%s = (nint)(%s)(&%s);' % (m.group(1), fntype, m.group(2)), s)
        # call: X[..](args)
        s = re.sub(r'(?<![\w>.])(' + name_re + idx + r')\(',
                   lambda m: '((%s)%s)(' % (fntype, m.group(1)), s)
        write(f, s)


# ---------------------------------------------------------------------------
# Before fixerr.
# ---------------------------------------------------------------------------

def dec_generic():
    for f in all_cs():
        s = read(f)
        # C's adjacent string literals ("a" "b") are one literal.
        s2 = re.sub(r'"([ \t]*\n[ \t]*)"', lambda m: '" +' + m.group(1) + '"', s)
        # assert(0 && "message")
        s2 = re.sub(r'Debug\.Assert\(0 && ("[^"]*")\)', r'Debug.Assert(false, \1)', s2)
        if s2 != s:
            write(f, s2)
    zero_arrays()


def zero_arrays():
    """vp9_zero(a) is memset(&a, 0, sizeof(a)). An array that C# holds as a
    fixed buffer or a stackalloc pointer decays to T*, and sizeof(T) would be a
    single element, so these become a memset of the declared size. (Struct and
    inline-array targets go through vp9_zero(ref x), which is exact.)"""
    files = all_cs()
    fixed, by_struct = {}, {}
    for f in files:
        for sm in re.finditer(r'\bstruct\s+(\w+)\s*\{(.*?)\n\}', read(f), re.S):
            for m in re.finditer(r'\bfixed\s+(\w+)\s+(\w+)\[([^\]]+)\]\s*;', sm.group(2)):
                fixed.setdefault(m.group(2), set()).add((m.group(1), m.group(3).strip()))
                by_struct[(sm.group(1), m.group(2))] = (m.group(1), m.group(3).strip())
    aliases = dict(re.findall(r'global using (\w+) = SIPSorcery\.VP9\.(\w+);', read('TypeAliases.cs')))
    for f in files:
        s = read(f)

        def rep(m):
            arg = m.group(1).strip()
            if arg.startswith('ref '):
                return m.group(0)
            mm = re.search(r'(\w+)\s*$', arg)
            if mm is None:
                return m.group(0)  # x[i] / (*p): an element, fixerr makes it vp9_zero(ref ...)
            name = mm.group(1)
            decls = list(re.finditer(r'\b(\w+)\*\s+' + name + r'\s*=\s*stackalloc\s+(\w+)\[([^\]]+)\]', s[:m.start()]))
            if decls:
                t, n = decls[-1].group(2), decls[-1].group(3)
            elif arg.startswith('*') or not re.search(r'(->|\.)\s*' + name + r'$', arg):
                return m.group(0)  # *p or a plain local: a struct, not a field's fixed buffer
            elif name in fixed and len(fixed[name]) == 1:
                t, n = next(iter(fixed[name]))
            elif name in fixed:
                # the struct of `var` in var->name, from its declaration `T* var`
                vm = re.match(r'(\w+)\s*(->|\.)\s*' + name + r'$', arg)
                d = re.findall(r'\b(\w+)\*?\s+' + vm.group(1) + r'\s*[=;,)]', s[:m.start()]) if vm else []
                sn = aliases.get(d[-1], d[-1]) if d else None
                if (sn, name) not in by_struct:
                    raise SystemExit('zero_arrays: ambiguous fixed buffer for vp9_zero(%s) in %s' % (arg, f))
                t, n = by_struct[(sn, name)]
            else:
                return m.group(0)  # a struct: fixerr makes it vp9_zero(ref x)
            return 'memset(%s, 0, (%s) * sizeof(%s))' % (arg, n, t)

        s2 = re.sub(r'\bvp9_zero\(([^()]*)\)', rep, s)
        if s2 != s:
            write(f, s2)


def dec_fn():
    fnarr(['common/vp9_reconintra.cs'], 'common/vp9_reconintra.cs',
          '''    private static readonly A4<intra_pred_fn>* pred = Tab.Zeroed<A4<intra_pred_fn>>(10);
    private static readonly A2<A4<intra_pred_fn>>* dc_pred = Tab.Zeroed<A2<A4<intra_pred_fn>>>(2);''',
          '''    // intra_pred_fn pred[INTRA_MODES][TX_SIZES], dc_pred[2][2][TX_SIZES] (stored as nint).
    private static readonly A4<nint>* pred = Tab.Zeroed<A4<nint>>(10);
    private static readonly A2<A4<nint>>* dc_pred = Tab.Zeroed<A2<A4<nint>>>(2);''',
          r'(?:dc_pred|pred)', 'intra_pred_fn')
    fnarr(['common/vp9_scale.cs', 'common/vp9_reconinter.cs', 'decoder/vp9_decodeframe.cs'], 'common/vp9_scale.cs',
          '    public A2<A2<A2<convolve_fn_t>>> predict;',
          '    public A2<A2<A2<nint>>> predict;   // convolve_fn_t predict[2][2][2] (stored as nint)',
          r'sf->predict', 'convolve_fn_t')
    # bool indices: C indexes with the 0/1 of a comparison.
    sub('common/vp9_reconinter.cs', 'sf->predict[subpel_x != 0][subpel_y != 0][@ref]',
        'sf->predict[subpel_x != 0 ? 1 : 0][subpel_y != 0 ? 1 : 0][@ref]')
    # transform_2d tables are pairs of function pointers (cols, rows). (c2cs now
    # sets a local struct table field by field itself, so this is a no-op there.)
    sub('common/vp9_idct.cs', '  transform_2d* IHT_4 = stackalloc transform_2d[4] { idct4_c, iadst4_c, idct4_c, iadst4_c };',
        '''  transform_2d* IHT_4 = stackalloc transform_2d[4];
  IHT_4[0].cols = &idct4_c; IHT_4[0].rows = &idct4_c;     // DCT_DCT  = 0
  IHT_4[1].cols = &iadst4_c; IHT_4[1].rows = &idct4_c;    // ADST_DCT = 1
  IHT_4[2].cols = &idct4_c; IHT_4[2].rows = &iadst4_c;    // DCT_ADST = 2
  IHT_4[3].cols = &iadst4_c; IHT_4[3].rows = &iadst4_c;   // ADST_ADST = 3''', optional=True)

    def idct(s):
        def r(m):
            fns = [x.strip().lstrip('&') for x in m.group(2).split(',')]
            return 'private static readonly transform_2d* %s = Tab.Make<transform_2d, nint>(\n        %s);' % (
                m.group(1), ', '.join('(nint)(transform_1d)(&%s)' % x for x in fns))
        return re.sub(r'private static readonly transform_2d\* (IHT_\d+) = Tab\.Make<transform_2d, delegate\*<short\*, short\*, void>>\(\s*(.*?)\);',
                      r, s, flags=re.S)
    write('common/vp9_idct.cs', idct(read('common/vp9_idct.cs')))
    # The C asserts DECLARE_ALIGNED buffers; the C# structs do not reproduce the
    # alignment (only SIMD needs it).
    resub('common/vp9_idct.cs', r'\n  Debug\.Assert\(\(\(intptr_t\)input\) % 32 == 0\);',
          '\n  // assert(((intptr_t)input) % 32 == 0): the C# structs do not reproduce\n'
          '  // DECLARE_ALIGNED (only SIMD kernels need it), so not checked here.')


def dec_alias():
    # Until the encoder is ported its types are missing; drop the aliases that use them.
    s = read('TypeAliases.cs').split('\n')
    enc = ('macroblock', 'search_site_config', 'vp9_sad_fn_ptr_t', 'vp9_variance_fn_ptr_t', 'vpx_psnr_pkt')
    s = [('// (encoder) ' + l) if any(re.search(r'\b' + e + r'\b', l) for e in enc) and not l.startswith('//') else l for l in s]
    write('TypeAliases.cs', '\n'.join(s))


def dec_api_image():
    # vpx_image.h: the plane #defines sit inside struct vpx_image, which c2cs
    # can't split; the planes field went with them.
    resub('vpx/vpx_image.cs', r'    // TODO\(c2cs\) field: #define VPX_PLANE_PACKED.*\n', '')
    sub('vpx/vpx_image.cs', '    public fixed int stride[4];\n',
        '    public P4<byte> planes;   // pointer to the top left pixel for each plane\n    public fixed int stride[4];\n')
    sub('vpx/vpx_image.cs', '    // ---- vpx_image.h ----\n',
        '''    // ---- vpx_image.h ----

    // Image data pointers (defined inside struct vpx_image in C).
    internal const int VPX_PLANE_PACKED = 0;   // To be used for all packed formats
    internal const int VPX_PLANE_Y = 0;        // Y (Luminance) plane
    internal const int VPX_PLANE_U = 1;        // U (Chroma) plane
    internal const int VPX_PLANE_V = 2;        // V (Chroma) plane
    internal const int VPX_PLANE_ALPHA = 3;    // A (Transparency) plane
''')


def dec_api_ctrl(note):
    # VPX_CTRL_USE_TYPE: the typed control wrappers C generates per control id.
    for f in ('vpx/vp8.cs', 'vpx/vp8dx.cs', 'vpx/vp8cx.cs'):
        s = read(f)
        s = re.sub(r'\n    internal static int __declspec\(/\*TODO\(c2cs\) param\*/int deprecated\)\n    \{\s*\n\s*return vpx_codec_control_\(ctx, ctrl_id, data\);\s*\n\s*\}', '', s)
        first = [True]

        def r(m):
            if first[0]:
                first[0] = False
                return note
            return ''
        write(f, re.sub(r'    // TODO\(c2cs\) top-level: VPX_CTRL_USE_TYPE.*\n', r, s))
    sub('vpx/vpx_encoder.cs', 'public A0<byte>/*TODO(c2cs) dim*/ pad;',
        'public fixed byte pad[124];   // 128 - sizeof(enum vpx_codec_cx_pkt_kind)')
    sub('vpx/vpx_encoder.cs', 'list->pkts[list->cnt++] = *pkt;', '(&list->pkts)[0][(int)list->cnt++] = *pkt;')


def dec_api():
    note = ('    // VPX_CTRL_USE_TYPE(...) declarations (typed vpx_codec_control_ wrappers per\n'
            '    // control id) are not ported; callers use vpx_codec_control_(ctx, id, (nint)arg).\n')
    dec_api_image()
    dec_api_ctrl(note)
    append('vpx/vpx_codec_internal.cs', '''
// C: the opaque struct vpx_codec_alg_priv; each codec interface defines its
// own (vp9_dx_alg_priv, vp9_cx_alg_priv) and the API layer only passes it on.
internal struct vpx_codec_alg_priv
{
}
''')
    append('vpx_util/vpx_thread.cs', '''
// C: struct VPxWorkerImpl is only defined in the multi-threaded build. The
// port's worker_threads (vpx_ports/worker_threads.cs) keeps a GCHandle to the
// worker's thread in impl_ instead, and never dereferences it as this struct.
internal struct VPxWorkerImpl
{
}
''')
    # The interface lives in native memory so its address can be returned. It is
    # worker_threads' (hand-written: threads for the hooks that run without
    # locks, the CONFIG_MULTITHREAD 0 functions above for the rest).
    sub('vpx_util/vpx_thread.cs',
        '    private static VPxWorkerInterface g_worker_interface = new VPxWorkerInterface { init = init, reset = reset, sync = sync, launch = launch, execute = execute, end = end };',
        '''    private static readonly VPxWorkerInterface* g_worker_interface_p = make_worker_interface();

    // The CONFIG_MULTITHREAD 0 interface above runs every job on the calling
    // thread; worker_threads.make_interface() threads the lock-free hooks.
    private static VPxWorkerInterface* make_worker_interface()
    {
        VPxWorkerInterface* p = Tab.Zeroed<VPxWorkerInterface>(1);
        *p = worker_threads.make_interface();
        return p;
    }''')
    sub('vpx_util/vpx_thread.cs', '  g_worker_interface = *winterface;', '  *g_worker_interface_p = *winterface;')
    sub('vpx_util/vpx_thread.cs', '  return &g_worker_interface;', '  return g_worker_interface_p;')


def dec_dsp():
    sub('vpx_dsp/bitreader.cs', 'public fixed uint8_t clear_buffer[sizeof(BD_VALUE) + 1];',
        'public fixed uint8_t clear_buffer[9];   // sizeof(BD_VALUE) + 1, BD_VALUE is 64-bit')
    sub('vpx_dsp/bitreader.cs', 'size_t n = VPXMIN(sizeof(r->clear_buffer), bytes_left);',
        'size_t n = VPXMIN((nuint)9, bytes_left);   // sizeof(r->clear_buffer)')
    # (BD_VALUE)*buffer++ : C# reads the cast as a multiplication.
    sub('vpx_dsp/bitreader.cs', 'value |= (BD_VALUE)*buffer++ << shift;', 'value |= (BD_VALUE)(*buffer++) << shift;')
    dec_dsp_shared()


def dec_dsp_shared():
    # intrapred: the gcc 4.8 branch is not taken (prune can't see __GNUC_MINOR__).
    s = read('vpx_dsp/intrapred.cs')
    a = s.index('// TODO(c2cs) pp: #if defined(__GNUC__) && __GNUC__ == 4')
    b = s.index('// TODO(c2cs) pp: #else', a)
    c = s.index('// TODO(c2cs) pp: #endif', b)
    s = s[:a] + s[b + len('// TODO(c2cs) pp: #else\n'):c] + s[c + len('// TODO(c2cs) pp: #endif\n'):]
    write('vpx_dsp/intrapred.cs', s)
    sub('vpx_scale/vpx_scale.cs', '''  typedef void Scale1D( byte *source, int source_step,
                          uint source_scale, uint source_length,
                          byte *dest, int dest_step,
                          uint dest_scale, uint dest_length);

  Scale1D Scale1Dv = scale1d_c;
  Scale1D Scale1Dh = scale1d_c;''', '''  // typedef void Scale1D(...)
  delegate*<byte*, int, uint, uint, byte*, int, uint, uint, void> Scale1Dv = &scale1d_c;
  delegate*<byte*, int, uint, uint, byte*, int, uint, uint, void> Scale1Dh = &scale1d_c;''')
    # (size_t)-(align) in yv12_align_addr: C# reads "(size_t) - (x)" as a subtraction.
    resub('vpx_scale/yv12config.cs', r'\(size_t\) - \(\s*(\w+)\)', r'unchecked((size_t)(-(nint)(\1)))', must='VP9' in os.getcwd())


def dec_common():
    # const vpx_prob (*partition_probs)[PARTITION_TYPES - 1]: c2cs reads the
    # pointer-to-array struct field as a plain pointer.
    sub('common/vp9_blockd.cs', '    public vpx_prob* partition_probs;',
        '    public A3<vpx_prob>* partition_probs;   // const vpx_prob (*partition_probs)[PARTITION_TYPES - 1]')
    sub('common/vp9_onyxc_int.cs', ': ( vpx_prob(*)[PARTITION_TYPES - 1]) cm->fc->partition_prob;',
        ': (A3<vpx_prob>*)&cm->fc->partition_prob;   // (vpx_prob(*)[PARTITION_TYPES - 1])')
    sub('common/vp9_onyxc_int.cs', '  return xd->partition_probs[ctx];', '  return (vpx_prob*)&xd->partition_probs[ctx];')
    # const struct { PARTITION_CONTEXT above, left; } partition_context_lookup[]:
    # an anonymous struct table.
    s = read('common/vp9_common_data.cs')
    m = re.search(r'    // TODO\(c2cs\) top-level: const struct \{ PARTITION_CONTEXT above; PARTITION_CONTEXT left; \} partition_context_lookup\[BLOCK_SIZES\] = \{(.*)\};\n', s)
    nums = re.findall(r'\d+', m.group(1))
    body = ('    // C: const struct { PARTITION_CONTEXT above, left; } partition_context_lookup[BLOCK_SIZES]\n'
            '    // (the 0bxxxx above/left bit patterns per block size, 4X4 to 64X64).\n'
            '    internal static readonly partition_context_pair* partition_context_lookup = Tab.Make<partition_context_pair, byte>(\n        '
            + ', '.join(nums) + ');\n')
    s = s[:m.start()] + body + s[m.end():]
    s = s.rstrip('\n') + '\n\ninternal struct partition_context_pair\n{\n    public PARTITION_CONTEXT above;\n    public PARTITION_CONTEXT left;\n}\n'
    write('common/vp9_common_data.cs', s)
    sub('common/vp9_reconinter.cs', '  uint8_t** buf_array = stackalloc uint8_t*[];\n  int* stride_array = stackalloc int[];',
        '  uint8_t** buf_array = stackalloc uint8_t*[3];\n  int* stride_array = stackalloc int[3];',
        optional=True)   # c2cs now sizes x[] = {...} locals from the initializer itself
    sub('common/vp9_mvref_common.cs', '[search_col == 0]]', '[search_col == 0 ? 1 : 0]]')


def dec_decoder():
    # C's decoder and encoder both define a ThreadData; the decoder's is renamed.
    for f in ('decoder/vp9_decoder.cs', 'decoder/vp9_decodeframe.cs'):
        resub(f, r'\bThreadData\b', 'DecThreadData')
    sub('decoder/vp9_decoder.cs', 'internal unsafe struct DecThreadData\n',
        '// C: ThreadData (renamed: the encoder has its own ThreadData).\ninternal unsafe struct DecThreadData\n')
    sub('decoder/vp9_decodeframe.cs', '  vpx_prob* probs = twd->xd.partition_probs[ctx];',
        '  vpx_prob* probs = (vpx_prob*)&twd->xd.partition_probs[ctx];')
    sub('decoder/vp9_dsubexp.cs', 'Debug.Assert(v < (int)(sizeof(inv_remap_prob_inv_map_table) / sizeof(inv_remap_prob_inv_map_table[0])));',
        'Debug.Assert(v < MAX_PROB);   // sizeof(inv_map_table) / sizeof(inv_map_table[0])', optional=True)
    sub('decoder/vp9_detokenize.cs', '(tran_low_t)-v;', '(tran_low_t)(-v);')
    sub('decoder/vp9_decodemv.cs', 'class0 ? mvcomp->class0_fp[d] : mvcomp->fp);',
        'class0 != 0 ? (vpx_prob*)&mvcomp->class0_fp[d] : (vpx_prob*)mvcomp->fp);')   # mvcomp->fp is a fixed buffer (already the element pointer)
    # Two block-scoped arrays of the same name in C, both hoisted by c2cs.
    sub('decoder/vp9_decodemv.cs', '  int_mv* tmp_mvs = stackalloc int_mv[MAX_MV_REF_CANDIDATES];\n  int_mv* tmp_mvs = stackalloc int_mv[MAX_MV_REF_CANDIDATES];\n',
        '  int_mv* tmp_mvs = stackalloc int_mv[MAX_MV_REF_CANDIDATES];   // (two block-scoped arrays in C)\n',
        optional=True)   # c2cs now hoists a repeated block-scoped array once itself
    sub('decoder/vp9_decodemv.cs', '  int_mv* best_ref_mvs = stackalloc int_mv[2] { 0, 0 };',
        '  int_mv* best_ref_mvs = stackalloc int_mv[2];   // { { 0 }, { 0 } } (stackalloc is zeroed)', optional=True)


def dec_pre():
    dec_generic()
    dec_fn()
    dec_alias()
    dec_api()
    dec_dsp()
    dec_common()
    dec_decoder()


def enc_pre():
    # struct ALT_REF_AQ (vp9_alt_ref_aq.h, a good-quality tool) and the external
    # rate control's FILE* log are opaque pointers the realtime build never sets.
    sub('encoder/vp9_encoder.cs', '    public ALT_REF_AQ* alt_ref_aq;\n',
        '    public void* alt_ref_aq;   // struct ALT_REF_AQ: not in the realtime build\n')
    sub('encoder/vp9_ext_ratectrl.cs', '    public FILE* log_file;\n', '    public void* log_file;   // FILE*\n')
    # fprintf(stderr, ...); abort(); -> an exception (C# needs the dead end to be visible).
    s = read('encoder/vp9_ext_ratectrl.cs')
    s = re.sub(r'fprintf\(stderr, ("[^"]*"), [^;]*\);\s*abort\(\);',
               lambda m: 'throw new InvalidOperationException(%s);' % m.group(1), s)
    write('encoder/vp9_ext_ratectrl.cs', s)
    # vpx_dsp/variance.h and vpx_filter.h both #define FILTER_BITS 7.
    sub('vpx_dsp/variance.cs', '    internal const int FILTER_BITS = 7;\n',
        '    // FILTER_BITS 7 comes from vpx_filter.h (variance.h repeats the same #define).\n')
    # (*fp)(args): C's explicit dereference of a function pointer.
    for f in all_cs():
        if f.startswith(('encoder', 'vpx_dsp')) or f == 'vp9_cx_iface.cs':
            resub(f, r'\(\*\(?(\w+(?:->|\.)[\w.>-]+?)\)?\)\(', r'\1(', must=False)
    # cond ? class0_fp[d] : fp: an inline array row and a fixed buffer, both vpx_prob*.
    sub('encoder/vp9_encodemv.cs', 'mv_class == MV_CLASS_0 ? mvcomp->class0_fp[d] : mvcomp->fp,',
        'mv_class == MV_CLASS_0 ? (vpx_prob*)&mvcomp->class0_fp[d] : mvcomp->fp,')
    # &(hp ? x->nmvcost_hp : x->nmvcost): int *nmvcost[2] arrays, decayed to int**.
    sub('encoder/vp9_rd.cs', 'cm->allow_high_precision_mv ? x->nmvcost_hp : x->nmvcost,',
        '(cm->allow_high_precision_mv != 0 ? (int**)&x->nmvcost_hp : (int**)&x->nmvcost),', cnt=2)
    # PSNR_STATS is a typedef of the anonymous struct vpx_psnr_pkt inside vpx_codec_cx_pkt.
    sub('TypeAliases.cs', '= vpx_psnr_pkt;', '= SIPSorcery.VP9.vpx_codec_cx_pkt_t_data_psnr;')
    # vp9_block.h: three #defines sit inside struct macroblock, ahead of bsse.
    sub('encoder/vp9_block.cs',
        '    // TODO(c2cs) field: #define SKIP_TXFM_NONE 0 #define SKIP_TXFM_AC_DC 1 #define SKIP_TXFM_AC_ONLY 2 int64_t bsse[MAX_MB_PLANE << 2]\n',
        '    public fixed int64_t bsse[MAX_MB_PLANE << 2];\n')
    sub('encoder/vp9_block.cs', '    // ---- vp9_block.h ----\n', '''    // ---- vp9_block.h ----

    // skip_txfm values (defined inside struct macroblock in C).
    internal const int SKIP_TXFM_NONE = 0;
    internal const int SKIP_TXFM_AC_DC = 1;
    internal const int SKIP_TXFM_AC_ONLY = 2;
''')
    # static const struct { int row; int col; } coord_lookup[16]: an anonymous struct table.
    s = read('encoder/vp9_encodeframe.cs')
    m = re.search(r'    // TODO\(c2cs\) top-level: static const struct \{ int row; int col; \} coord_lookup\[16\] = \{(.*)\};\n', s)
    nums = re.findall(r'\d+', m.group(1))
    s = s[:m.start()] + ('    // C: static const struct { int row; int col; } coord_lookup[16]\n'
                         '    private static readonly coord_pair* coord_lookup = Tab.Make<coord_pair, int>(\n        '
                         + ', '.join(nums) + ');\n') + s[m.end():]
    s = s.rstrip('\n') + '\n\ninternal struct coord_pair\n{\n    public int row;\n    public int col;\n}\n'
    write('encoder/vp9_encodeframe.cs', s)
    # struct PC_TREE *split[4] inside PC_TREE: the CLR's type loader rejects a generic
    # P4<PC_TREE> in PC_TREE's own layout, so the self-reference gets a plain struct.
    sub('encoder/vp9_context_tree.cs', '    [FieldOffset(0)] public P4<PC_TREE> split;\n',
        '    [FieldOffset(0)] public PC_TREE_P4 split;\n')
    append('encoder/vp9_context_tree.cs', '''
// struct PC_TREE *[4]: non-generic, as PC_TREE refers to itself.
internal unsafe struct PC_TREE_P4
{
    private PC_TREE* e0, e1, e2, e3;
    public ref PC_TREE* this[int i] { [MethodImpl(MethodImplOptions.AggressiveInlining)] get { Debug.Assert((uint)i < 4); fixed (PC_TREE** p = &e0) return ref p[i]; } }
}
''')
    # enum { ENCODED = 0, ENCODING, NEED_TO_ENCODE } encode_empty_frame_state (unused).
    sub('encoder/vp9_svc_layercontext.cs',
        '    // TODO(c2cs) field: enum { ENCODED = 0, ENCODING, NEED_TO_ENCODE } encode_empty_frame_state\n',
        '    public int encode_empty_frame_state;   // enum { ENCODED = 0, ENCODING, NEED_TO_ENCODE }\n')


def enc_cx():
    f = 'vp9_cx_iface.cs'
    s = read(f)
    # C: each interface defines its own struct vpx_codec_alg_priv (the decoder's
    # is vp9_dx_alg_priv); the API layer only passes the opaque pointer on.
    s = re.sub(r'\bvpx_codec_alg_priv_t\b', 'vp9_cx_alg_priv', s)
    s = s.replace('internal unsafe struct vpx_codec_alg_priv\n',
                  '// C: struct vpx_codec_alg_priv (each codec interface defines its own).\ninternal unsafe struct vp9_cx_alg_priv\n')
    s = re.sub(r'\bvpx_codec_alg_priv_pkt_list', 'vp9_cx_alg_priv_pkt_list', s)
    # vp9_dump_encoder_config: an fprintf of every field for the SimpleEncode API.
    a = s.index('    internal static void vp9_dump_encoder_config(')
    b = s.index('    internal static FRAME_INFO vp9_get_frame_info(', a)
    s = s[:a] + '    // vp9_dump_encoder_config (a debug dump of every field, for the SimpleEncode API) is not ported.\n\n' + s[b:]
    # CAST(id, args) is id##__value(args), the va_arg of the type vp8cx.h's
    # VPX_CTRL_USE_TYPE(id, type) gives; the port's va_list is the argument.
    ctrl_types = {
        'VP8E_SET_CPUUSED': 'int', 'VP8E_SET_TUNING': 'int', 'VP9E_SET_ALT_REF_AQ': 'int',
        'VP9E_SET_COLOR_RANGE': 'int', 'VP9E_SET_COLOR_SPACE': 'int', 'VP9E_SET_KEY_FRAME_FILTERING': 'int',
        'VP9E_SET_TILE_COLUMNS': 'int', 'VP9E_SET_TILE_ROWS': 'int', 'VP9E_SET_TPL': 'int',
        'VP9E_SET_TUNE_CONTENT': 'int', 'VP9E_SET_EXTERNAL_RATE_CONTROL': 'vpx_rc_funcs_t*',
    }
    s = re.sub(r'\b([A-Z0-9_]+)__value\(\s*args\)',
               lambda m: '((%s)args)' % ctrl_types.get(m.group(1), 'uint'), s)
    # vpx_codec_pkt_list_init(m): a comma expression in C.
    s = re.sub(r'\(&ctx->pkt_list\)->alloc\.head\.cnt = 0, *\n( *)\(&ctx->pkt_list\)->alloc\.head\.max = [^;]*;',
               lambda m: 'ctx->pkt_list.alloc.head.cnt = 0;\n%sctx->pkt_list.alloc.head.max = 256;   // vpx_codec_pkt_list_init: NELEMENTS(alloc.pkts)' % m.group(1), s)
    # The control map: C casts each ctrl through the opaque alg priv.
    s = re.sub(r'(p\[\d+\]\.fn) = (\w+);',
               lambda m: '%s = %s;' % (m.group(1), 'null' if m.group(2) == 'null' else 'ctrl(&%s)' % m.group(2)), s)
    old = s[s.index('    internal static vpx_codec_iface_t* vpx_codec_vp9_cx()'):s.index('    private static vpx_codec_enc_cfg_t get_enc_cfg(')]
    s = s.replace(old, '''    private static vpx_codec_control_fn_t ctrl(delegate*<vp9_cx_alg_priv*, va_list, vpx_codec_err_t> f) => (vpx_codec_control_fn_t)(void*)f;

    internal static readonly vpx_codec_iface_t* vpx_codec_vp9_cx_algo = make_vp9_cx_iface();

    internal static vpx_codec_iface_t* vpx_codec_vp9_cx() { return vpx_codec_vp9_cx_algo; }

    // CODEC_INTERFACE(vpx_codec_vp9_cx) = { ... }
    private static vpx_codec_iface_t* make_vp9_cx_iface()
    {
        vpx_codec_iface_t* iface = Tab.Zeroed<vpx_codec_iface_t>(1);
        iface->name = cstr("WebM Project VP9 Encoder");   // VERSION_STRING is empty
        iface->abi_version = VPX_CODEC_INTERNAL_ABI_VERSION;
        iface->caps = VPX_CODEC_CAP_ENCODER | VPX_CODEC_CAP_PSNR;
        iface->init = &encoder_init;
        iface->destroy = (vpx_codec_destroy_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_codec_err_t>)&encoder_destroy;
        iface->ctrl_maps = encoder_ctrl_maps;
        // no decoder entries (C: NULLs)
        iface->enc.cfg_map_count = 1;
        iface->enc.cfg_maps = encoder_usage_cfg_map;
        iface->enc.encode = (vpx_codec_encode_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_image_t*, vpx_codec_pts_t, uint, vpx_enc_frame_flags_t, vpx_enc_deadline_t, vpx_codec_err_t>)&encoder_encode;
        iface->enc.get_cx_data = (vpx_codec_get_cx_data_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_codec_iter_t*, vpx_codec_cx_pkt_t*>)&encoder_get_cxdata;
        iface->enc.cfg_set = (vpx_codec_enc_config_set_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_codec_enc_cfg_t*, vpx_codec_err_t>)&encoder_set_config;
        iface->enc.get_glob_hdrs = null;
        iface->enc.get_preview = (vpx_codec_get_preview_frame_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_image_t*>)&encoder_get_preview;
        iface->enc.mr_get_mem_loc = null;
        return iface;
    }

''')
    write(f, s)


def threads():
    # vpx_ports/worker_threads.cs runs these hooks' jobs on threads, telling them
    # apart by address, so they become internal.
    sub('encoder/vp9_ethread.cs', '    private static int enc_worker_hook(', '    internal static int enc_worker_hook(')
    sub('encoder/vp9_bitstream.cs', '    private static int encode_tile_worker(', '    internal static int encode_tile_worker(')
    sub('common/vp9_thread_common.cs', '    private static int loop_filter_row_worker(', '    internal static int loop_filter_row_worker(')
    sub('decoder/vp9_decodeframe.cs', '    private static int tile_worker_hook(', '    internal static int tile_worker_hook(')
    # sync_read and sync_write: CONFIG_MULTITHREAD 0 leaves them empty; the loop
    # filter's row workers wait on cur_sb_col as libvpx does under its mutex.
    resub('common/vp9_thread_common.cs',
          r'(    private static void sync_read\(VP9LfSync\* lf_sync, int r, int c\)\n    \{\n)(?:  _ = \w+;\n)+\}',
          r'\1  worker_threads.lf_sync_read(lf_sync, r, c);\n}')
    resub('common/vp9_thread_common.cs',
          r'(    private static void sync_write\(VP9LfSync\* lf_sync, int r, int c, int sb_cols\)\n    \{\n)(?:  _ = \w+;\n)+\}',
          r'\1  worker_threads.lf_sync_write(lf_sync, r, c, sb_cols);\n}')
    # The loop filter's workers: libvpx caps them at the tile columns (4 at
    # 1080p), as its mutexes "don't scale well beyond that". A row waits on the
    # row above whoever filters it, so the filtering is the same for any number,
    # and worker_threads' waits do scale: every worker filters, up to a worker a
    # superblock row.
    sub('common/vp9_thread_common.cs',
        '  int num_workers = VPXMIN(nworkers, VPXMIN(num_tile_cols, sb_rows));',
        '  int num_workers = VPXMIN(nworkers, sb_rows);')
    # Packing the bitstream while the loop filter runs (worker_threads.cs's
    # pack_bitstream): loopfilter_frame picks the filter level and then, when
    # there are workers to spare, leaves the filtering to pack_bitstream, which
    # filters on some workers while the tiles are packed on the others. The
    # encoder frees its helper thread with its workers.
    sub('encoder/vp9_encoder.cs',
        """  if (lf->filter_level > 0 && is_reference_frame) {
    vp9_build_mask_frame(cm, lf->filter_level, 0);
""",
        """  if (lf->filter_level > 0 && is_reference_frame) {
    if (worker_threads.defer_loop_filter(cpi, xd) != 0) return;
    vp9_build_mask_frame(cm, lf->filter_level, 0);
""")
    sub('encoder/vp9_encoder.cs',
        """  loopfilter_frame(cpi, cm);

  if (cpi->rc.use_post_encode_drop) save_coding_context(cpi);

  // build the bitstream
  vp9_pack_bitstream(cpi, dest, dest_size, size);
""",
        """  loopfilter_frame(cpi, cm);

  if (cpi->rc.use_post_encode_drop) save_coding_context(cpi);

  // build the bitstream
  worker_threads.pack_bitstream(cpi, dest, dest_size, size);
""")
    sub('encoder/vp9_encoder.cs',
        """  vp9_row_mt_mem_dealloc(cpi);
  vp9_encode_free_mt_data(cpi);
""",
        """  vp9_row_mt_mem_dealloc(cpi);
  worker_threads.release(cpi);
  vp9_encode_free_mt_data(cpi);
""")
    # Row based multithreading (vp9_ethread.c's enc_row_mt_worker_hook): the
    # workers take superblock rows from each tile's job queue, a row waiting on
    # the row above as the loop filter's do. CONFIG_MULTITHREAD 0 leaves
    # vp9_row_mt_sync_read and _write empty and the queues unlocked
    # (vp9_multi_thread.c takes job_mutex around them), so worker_threads does
    # the waiting and takes the jobs atomically.
    sub('encoder/vp9_ethread.cs', '    private static int enc_row_mt_worker_hook(', '    internal static int enc_row_mt_worker_hook(')
    resub('encoder/vp9_ethread.cs',
          r'(    internal static void vp9_row_mt_sync_read\(VP9RowMTSync\* row_mt_sync, int r, int c\)\n    \{\n)(?:  _ = \w+;\n)+\}',
          r'\1  worker_threads.row_mt_sync_read(row_mt_sync, r, c);\n}')
    resub('encoder/vp9_ethread.cs',
          r'(    internal static void vp9_row_mt_sync_write\(VP9RowMTSync\* row_mt_sync, int r, int c, int cols\)\n    \{\n)(?:  _ = \w+;\n)+\}',
          r'\1  worker_threads.row_mt_sync_write(row_mt_sync, r, c, cols);\n}')
    sub('encoder/vp9_multi_thread.cs',
        '''  next = job_queue_hdl->next;
  if (next != null) {
    JobQueue* job_queue = (JobQueue *)next;
    job_info = &job_queue->job_info;
    // Update the next job in the queue
    job_queue_hdl->next = job_queue->next;
    job_queue_hdl->num_jobs_acquired++;
  }
''',
        '''  next = worker_threads.job_queue_take(job_queue_hdl);
  if (next != null) {
    JobQueue* job_queue = (JobQueue *)next;
    job_info = &job_queue->job_info;
  }
''')
    sub('encoder/vp9_multi_thread.cs',
        'multi_thread_ctxt->jobs_per_tile_col - job_queue_hndl->num_jobs_acquired;',
        'multi_thread_ctxt->jobs_per_tile_col - worker_threads.job_queue_taken(job_queue_hndl);')


def all_pre():
    dec_generic()
    dec_fn()
    dec_api()
    dec_dsp()
    dec_common()
    dec_decoder()
    enc_pre()
    enc_cx()
    threads()


# ---------------------------------------------------------------------------
# After fixerr.
# ---------------------------------------------------------------------------

def addr_fixed():
    """`&p->buf` on a C# fixed buffer is not the buffer's address: `p->buf` is
    already the element pointer (a value), and C# takes the address of a
    temporary copy of it. C's `&p->buf` / array decay both mean the first
    element, so the `&` goes. A name that is also an ordinary field somewhere
    is resolved by the base variable's declared type, or reported."""
    files = all_cs()
    fixed, plain = {}, {}
    for f in files:
        s = read(f)
        for sm in re.finditer(r'\bstruct\s+(\w+)\s*\{(.*?)\n\}', s, re.S):
            for m in re.finditer(r'public\s+fixed\s+\w+\s+(\w+)\[', sm.group(2)):
                fixed.setdefault(m.group(1), set()).add(sm.group(1))
            for m in re.finditer(r'public\s+(?!fixed\b)[\w<>*, ]+?\s+(\w+)\s*;', sm.group(2)):
                plain.setdefault(m.group(1), set()).add(sm.group(1))
    names = sorted(fixed)
    pat = re.compile(r'&\s*(\w+)\s*(->|\.)\s*(' + '|'.join(names) + r')\b(?!\s*\[)')
    for f in files:
        s = read(f)

        def rep(m):
            var, name = m.group(1), m.group(3)
            if name in plain:
                # the struct type of `var`, from a declaration `T* var` / `T var`
                d = re.findall(r'\b(\w+)\*?\s+' + var + r'\s*[=;,)]', s[:m.start()])
                if not d or d[-1] not in fixed[name]:
                    if not d or d[-1] not in plain[name]:
                        print('addr_fixed: check %s: %s' % (f, m.group(0)))
                    return m.group(0)
            return '%s%s%s' % (var, m.group(2), name)

        s2 = pat.sub(rep, s)
        if s2 != s:
            write(f, s2)


def warnings():
    """Compiler warnings the C idioms leave in the C# (the build is warning free).
    None changes what the code does."""
    # ERROR(msg) is do { ...; return VPX_CODEC_INVALID_PARAM; } while (0), so the
    # default case's break after it is unreachable (CS0162).
    resub('vp9_cx_iface.cs',
          r'(Only YV12, I420, I422, I444, I440, NV12 images are supported\."\);'
          r'\s*return VPX_CODEC_INVALID_PARAM;\s*\} while \(0 != 0\);)\n\s*break;\n',
          r'\1\n', count=1)
    # #define MODEL_MODE 1 as a const makes the `else if (MODEL_MODE == 0)` branch
    # unreachable (CS0162). static readonly keeps libvpx's code; the JIT still folds it.
    sub('vpx_dsp/skin_detection.cs', '    private const int MODEL_MODE = 1;\n',
        '    // static readonly, not const: a const makes the MODEL_MODE == 0 branch unreachable (CS0162).\n'
        '    private static readonly int MODEL_MODE = 1;\n')
    # iadst4_c's inputs are tran_low_t (short): OR-ing them sign-extends each to int
    # (CS0675). The OR is zero only when all four are, with or without the extension.
    sub('vpx_dsp/inv_txfm.cs', '  if ((x0 | x1 | x2 | x3) == 0) {\n    memset(output, 0, 4 * sizeof(tran_low_t));',
        '  if (((int)x0 | (int)x1 | (int)x2 | (int)x3) == 0) {\n    memset(output, 0, 4 * sizeof(tran_low_t));')
    # full_pixel_diamond tells whether it chose the skip-row SAD by comparing function
    # pointers, sad_fn_ptr.sdf != fn_ptr->sdf (CS8909: the same method can have two
    # addresses). A flag set where it switches to fn_ptr->sdsf says the same.
    f = 'encoder/vp9_mcomp.cs'
    sub(f, '  sad_fn_ptr.sdf = fn_ptr->sdf;\n  sad_fn_ptr.sdx4df = fn_ptr->sdx4df;\n',
        '  sad_fn_ptr.sdf = fn_ptr->sdf;\n  sad_fn_ptr.sdx4df = fn_ptr->sdx4df;\n'
        '  bool skip_row_sad = false;   // C: sad_fn_ptr.sdf != fn_ptr->sdf\n')
    sub(f, '      sad_fn_ptr.sdf = fn_ptr->sdsf;\n      sad_fn_ptr.sdx4df = fn_ptr->sdsx4df;\n',
        '      sad_fn_ptr.sdf = fn_ptr->sdsf;\n      sad_fn_ptr.sdx4df = fn_ptr->sdsx4df;\n'
        '      skip_row_sad = true;\n')
    sub(f, '  if (sad_fn_ptr.sdf != fn_ptr->sdf) {\n', '  if (skip_row_sad) {\n')


def discarded_reads():
    """Reads through a pointer whose value is thrown away: C's (void)p->f, a constant 0 times
    p->f (LAYER_IDS_TO_IDX(0, ...), RDCOST(..., 0, ...)) and a local nothing reads. Roslyn
    keeps such a read for its null check, as a load of the whole struct then pop. CoreCLR's
    JIT makes that a null check, but Mono (Unity) copies the struct onto the stack: VP9_COMP
    is 937 KB, so one in calc_active_worst_quality_one_pass_cbr overflowed a 1 MB thread stack
    on the first inter frame. The reads do nothing in C, so they go. The unit tests check the
    IL for any that come back (StackFrameTests)."""
    removed = 0
    for f in all_cs():
        if f.startswith('netstandard'):
            continue
        s = read(f)
        s2, n1 = re.subn(r'^[ \t]*_ = (?:\w+->[\w.>-]+|\*\w+);[ \t]*\n', '', s, flags=re.M)
        s2, n2 = re.subn(r'(\(0\)|\(\(int64_t\)\( 0\)\)) \* \(\s*\w+->[\w.]+\)', r'\1', s2)
        if s2 != s:
            write(f, s2)
            removed += n1 + n2
    if removed != 13:
        raise SystemExit('discarded_reads: expected 13 reads, removed %d' % removed)
    sub('common/vp9_thread_common.cs', '  int num_tile_cols = 1 << cm->log2_tile_cols;\n', '')


def dec_post():
    addr_fixed()


def all_post():
    addr_fixed()
    warnings()
    discarded_reads()


def dbg_hooks():
    """DEBUG-TRACE: the trace lines refharness/src/vp9trace.c also writes."""
    sub('vpx_dsp/bitreader.cs', '''  r->range = range;

  return (int)bit;''', '''  r->range = range;
  if (dbg.on) dbg.trace("r " + prob + " " + bit);   // DEBUG-TRACE

  return (int)bit;''')
    sub('decoder/vp9_detokenize.cs', '''    private static int read_bool(vpx_reader* r, int prob, BD_VALUE* value, int* count, uint* range)
    {''', '''    private static int read_bool(vpx_reader* r, int prob, BD_VALUE* value, int* count, uint* range)
    {
  int dbg_b = read_bool_(r, prob, value, count, range);   // DEBUG-TRACE
  if (dbg.on) dbg.trace("r " + prob + " " + dbg_b);
  return dbg_b;
}

    private static int read_bool_(vpx_reader* r, int prob, BD_VALUE* value, int* count, uint* range)
    {''')
    sub('decoder/vp9_decodeframe.cs', '''  vpx_reader* r = &twd->bit_reader;
  MACROBLOCKD* xd = &twd->xd;
''', '''  vpx_reader* r = &twd->bit_reader;
  MACROBLOCKD* xd = &twd->xd;
  if (dbg.on) dbg.trace("b " + mi_row + " " + mi_col + " " + (int)bsize);   // DEBUG-TRACE
''')
    sub('decoder/vp9_decodeframe.cs', '''  *cm->fc = cm->frame_contexts[cm->frame_context_idx];
''', '''  *cm->fc = cm->frame_contexts[cm->frame_context_idx];
  dbg.fc("load", cm->fc);   // DEBUG-TRACE
''')
    sub('decoder/vp9_decodeframe.cs', '''  new_fb->corrupted = read_compressed_header(pbi, data, first_partition_size);
''', '''  new_fb->corrupted = read_compressed_header(pbi, data, first_partition_size);
  dbg.fc("hdr", cm->fc);   // DEBUG-TRACE
''')
    sub('decoder/vp9_decodeframe.cs', '''    cm->frame_contexts[cm->frame_context_idx] = *cm->fc;
}''', '''    cm->frame_contexts[cm->frame_context_idx] = *cm->fc;
  dbg.fc("end", cm->fc);   // DEBUG-TRACE
}''')


if __name__ == '__main__':
    for name in sys.argv[1:]:
        globals()[name]()
