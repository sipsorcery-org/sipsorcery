#!/usr/bin/env python3
"""patches_av1.py - the hand fixes applied on top of c2cs.py's AV1 output, kept as a
script so a regeneration reproduces the C# exactly (run by regen_av1.py, from
src/Codecs/SIPSorcery.AV1/Decoder).

  c_source  on the pruned C, before the translation: what the port leaves out, and C
            the translator has no form for
  pre       before cmacros.py and fixerr.py: what C has and C# has no form for
  post      after them: what reads or runs better than the mechanical fix
"""
import os
import re
import shutil
import sys

VP9_TOOLS = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..',
                                         'libvpx-vp9-dotnet-port', 'refharness', 'tools'))
sys.path.insert(0, VP9_TOOLS)
import patches  # noqa: E402
from patches import read, write, sub, resub, append, all_cs as _all_cs  # noqa: E402


def all_cs():
    return [f for f in (x.replace(os.sep, '/') for x in _all_cs())
            if not f.startswith(('simd/', 'aom_ports/', 'aom_mem/')) and f != 'TypeAliases.cs']


patches.all_cs = all_cs


# ---------------------------------------------------------------------------
# On the C.
# ---------------------------------------------------------------------------

def cut(s, a, b, new=''):
    """s without the text from a up to b (b is kept)."""
    i = s.index(a)
    return s[:i] + new + s[s.index(b, i + len(a)):]


def drop_function(s, head):
    """s without the function whose definition starts with head."""
    i = s.index(head)
    d, k = 0, s.index('{', i)
    while True:
        d += {'{': 1, '}': -1}.get(s[k], 0)
        k += 1
        if d == 0:
            return s[:i] + s[k:].lstrip('\n')


def rename_block(s, decl, old, new, every=True):
    """C lets an inner block's local hide an outer one, C# doesn't: renames the local declared
    by the text decl, from there to the end of its block."""
    k = 0
    while True:
        i = s.find(decl, k)
        if i < 0:
            break
        d, e = 0, i
        while d >= 0:
            d += {'{': 1, '}': -1}.get(s[e], 0)
            e += 1
        part = re.sub(r'(?<![\w.])(?<!->)' + old + r'\b', new, s[i:e])
        s = s[:i] + part + s[e:]
        k = i + len(decl) + len(new)
        if not every:
            break
    return s


def c_source(pruned):
    def c(f, fn):
        p = os.path.join(pruned, f)
        s = open(p, encoding='utf-8').read()
        s2 = fn(s)
        if s2 == s:
            raise SystemExit('c_source: nothing changed in ' + f)
        open(p, 'w', encoding='utf-8', newline='\n').write(s2)

    # GCC's attributes: empty for the reference build's compiler.
    for d, _, fs in os.walk(pruned):
        for f in fs:
            p = os.path.join(d, f)
            s = open(p, encoding='utf-8').read()
            s2 = re.sub(r'^#\s*define (LIBAOM_FORMAT_PRINTF|OD_ARG_NONNULL|OD_WARN_UNUSED_RESULT|OD_GNUC_PREREQ)\b(?:.*\\\n)*.*\n', '', s, flags=re.M)
            s2 = re.sub(r'\b(?:LIBAOM_FORMAT_PRINTF|OD_ARG_NONNULL)\(\d+(?:, \d+)?\)|\bOD_WARN_UNUSED_RESULT\b', '', s2)
            s2 = re.sub(r'\benum ATTRIBUTE_PACKED\b', 'enum', s2)
            # a macro's parameter list on several lines
            s2 = re.sub(r'^#define \w+\((?:[^()\n\\]|\\\n)*\)', lambda m: re.sub(r'\s*\\\n\s*', ' ', m.group(0)), s2, flags=re.M)
            s2 = re.sub(r'\bAOM_FALLTHROUGH_INTENDED;', '__attribute__((fallthrough));', s2)
            s2 = re.sub(r'^\s*fprintf\(\s*stderr,[^;]*;\n', '', s2, flags=re.M)
            if s2 != s:
                open(p, 'w', encoding='utf-8', newline='\n').write(s2)

    def codec(s):
        # Hand-written in pre(): C# has params object[] for C's variable arguments, and an
        # exception for longjmp.
        for h in ('static void set_error(', 'void aom_set_error(', 'void aom_internal_error('):
            s = drop_function(s, h)
        s = s.replace('int ctrl_id, ...) {', 'int ctrl_id, va_list ap) {')
        s = s.replace('      va_list ap;\n      va_start(ap, ctrl_id);\n', '').replace('      va_end(ap);\n', '')
        return s
    c('aom/src/aom_codec.c', codec)
    c('aom/aom_codec.h', lambda s: s.replace('    /**< Encoder Configuration Pointer */\n    const struct aom_codec_enc_cfg *enc;\n', ''))

    def internal(s):
        # the encoder's half of the interface
        s = cut(s, 'typedef aom_codec_err_t (*aom_codec_encode_fn_t)', '/*!\\brief Decoder algorithm interface')
        s = cut(s, '  struct aom_codec_enc_iface {', '  aom_codec_set_option_fn_t set_option;')
        s = cut(s, '  struct {\n    aom_fixed_buf_t cx_data_dst_buf;', '};')
        s = cut(s, 'struct aom_codec_pkt_list {', '#include <stdio.h>')
        return s
    c('aom/internal/aom_codec_internal.h', internal)
    c('aom/aom_image.h', lambda s: s.replace('#define AOM_HAVE_IMG_FMT_NV12 1\n', ''))

    c('aom/internal/aom_codec_internal.h', lambda s: s.replace('  jmp_buf jmp;\n', ''))   # C#: an exception
    # Unions of named fields and an array over them: the fields, with the array as a pointer
    # to the first (yv12_unions).
    c('aom_scale/yv12config.h', lambda s: re.sub(r'  union \{\n    struct \{\n(.*?)    \};\n    [\w ]+ \*?\w+\[\d\];\n  \};\n', r'\1', s, flags=re.S))
    # Forward declarations of tables.
    c('av1/common/quant_common.c', lambda s: re.sub(r'^static const qm_val_t i?wt_matrix_ref\[[^;{=]*\];\n', '', s, flags=re.M))
    c('av1/common/restoration.h', lambda s: re.sub(r'#if SGRPROJ_BORDER_(\w+) >= WIENER_BORDER_\1\n(#define.*\n)#else\n.*\n#endif.*\n', r'\2', s))

    c('av1/common/reconinter.c', lambda s: rename_block(s, 'const uint8_t *mask =\n          av1_get_contiguous', 'mask', 'wedge_mask'))
    c('av1/common/mvref_common.c', lambda s: s.replace('mv_ref_list ? mv_ref_list[ref_frame] : NULL', 'mv_ref_list ? &mv_ref_list[ref_frame][0] : NULL'))
    # Set only #if !defined(NDEBUG), which prune.py takes as defined.
    c('av1/common/idct.c', lambda s: s.replace('  assert(av1_ext_tx_used[txfm_param->tx_set_type][txfm_param->tx_type]);\n', ''))
    # The Wiener filter finds its kernel's place in a table from the address, which needs the
    # structs that hold it 16 byte aligned. It only ever steps whole pixels (x_step_q4 is 16),
    # which use the one kernel, so take that as the table.
    c('av1/common/convolve.c', lambda s: s.replace('return (const InterpKernel *)(((intptr_t)filter) & ~((intptr_t)0xFF));', 'return (const InterpKernel *)filter;'))
    c('av1/common/reconinter.h', lambda s: drop_function(s, 'static inline void highbd_inter_predictor('))
    c('av1/decoder/decodemv.c', lambda s: s.replace('int_mv ref_mv[2] = { nearestmv[0], nearestmv[1] };', 'int_mv ref_mv[2];\n  ref_mv[0] = nearestmv[0];\n  ref_mv[1] = nearestmv[1];')
      .replace('class0 ? mvcomp->class0_fp_cdf[d] : mvcomp->fp_cdf', 'class0 ? &mvcomp->class0_fp_cdf[d][0] : &mvcomp->fp_cdf[0]'))
    c('av1/decoder/decodemv.c', lambda s: rename_block(s, 'const int bit = READ_REF_BIT(uni_comp_ref_p);', 'bit', 'uni_bit'))
    c('av1/decoder/grain_synthesis.c', lambda s: rename_block(s, 'int i = y ? 1 : 0;', 'i', 'first_i'))

    def frame(s):
        s = rename_block(s, 'TileDataDec *const tile_data = pbi->tile_data + row * tiles->cols + col;', 'tile_data', 'this_tile')
        s = rename_block(s, 'TileDataDec *tile_data = pbi->tile_data + row * tiles->cols + col;', 'tile_data', 'this_tile')
        return rename_block(s, 'TileDataDec *const tile_data = pbi->tile_data + i;', 'tile_data', 'this_tile')
    c('av1/decoder/decodeframe.c', frame)
    # libaom's encoder filters neighbouring blocks with the same limits together (lpf_opt_level 1);
    # its decoder does not. The picture is the same, and the SIMD kernels do 16 pixels in one go.
    c('av1/decoder/decodeframe.c', lambda s: s.replace('pbi->num_workers, &pbi->lf_row_sync, 0);', 'pbi->num_workers, &pbi->lf_row_sync, 1);'))
    c('av1/decoder/obu.c', lambda s: s.replace('offsetof(SequenceHeader, op_params)', '(size_t)((const uint8_t *)&seq_params_old->op_params - (const uint8_t *)seq_params_old)'))

    def copy_fun(s):
        # a typedef inside a function: at file level (the same type in both files)
        m = re.search(r'  typedef void \(\*copy_fun\)\(.*?\);\n', s, re.S)
        s = s.replace(m.group(0), '')
        if 'static void loop_restoration_copy_planes(' not in s:
            return s
        return s.replace('static void loop_restoration_copy_planes(', m.group(0).lstrip() + '\nstatic void loop_restoration_copy_planes(', 1)
    c('av1/common/restoration.c', copy_fun)
    c('av1/common/resize.c', lambda s: re.sub(r'#if UPSCALE_NORMATIVE_TAPS == 8\n(.*?)#else.*?#endif[^\n]*\n', r'\1', s, flags=re.S))
    c('av1/common/thread_common.c', copy_fun)
    c('av1/common/pred_common.c', lambda s: s.replace('if (v_left == v_above) ++left_idx, --left_n;', 'if (v_left == v_above) {\n        ++left_idx;\n        --left_n;\n      }')
      .replace('++left_idx, --left_n;', '++left_idx;\n      --left_n;').replace('++above_idx, --above_n;', '++above_idx;\n      --above_n;'))
    c('av1/decoder/decodeframe.c', lambda s: re.sub(
        r'BUFFER_SET ctx = \{ \{.*?\} \};', 'BUFFER_SET ctx;\n' + ''.join(
            '      ctx.plane[%d] = xd->plane[%d].dst.buf;\n      ctx.stride[%d] = xd->plane[%d].dst.stride;\n' % (i, i, i, i) for i in range(3)).rstrip(), s, count=1, flags=re.S))

    def iface(s):
        # the inspection interface (CONFIG_INSPECTION) and its callbacks
        s = cut(s, '// Decoder interface for inspecting frame data.', 'aom_codec_iface_t *aom_codec_av1_dx(void)')
        s = cut(s, '  {\n      // NOLINT\n      0,\n', '  NULL  // aom_codec_set_option_fn_t')
        for name, ident in (('ctrl_get_mi_info', 'AV1D_GET_MI_INFO'), ('ctrl_get_accounting', 'AV1_GET_ACCOUNTING'),
                            ('ctrl_set_inspection_callback', 'AV1_SET_INSPECTION_CALLBACK')):
            s = drop_function(s, 'static aom_codec_err_t %s(' % name)
            s = s.replace('  { %s, %s },\n' % (ident, name), '')
        return s
    c('av1/av1_dx_iface.c', iface)

    def thread(s):
        s = cut(s, '#ifdef HAVE_PTHREAD_SETNAME_NP', '  pthread_mutex_lock(&worker->impl_->mutex_);\n  for (;;)')
        s = s.replace('static THREADFN thread_loop(', 'static void *thread_loop(').replace('return THREAD_EXIT_SUCCESS;', 'return NULL;')
        # threading.cs's pthread calls can't fail, so only pthread_create's error is left.
        s = cut(s, '    if (pthread_mutex_init(&worker->impl_->mutex_, NULL)) {', '    pthread_mutex_lock(&worker->impl_->mutex_);\n    ok =',
                '    pthread_mutex_init(&worker->impl_->mutex_, NULL);\n    pthread_cond_init(&worker->impl_->condition_, NULL);\n')
        s = s.replace('&attr, thread_loop', 'NULL, thread_loop').replace('    pthread_attr_destroy(&attr);\n', '')
        s = s.replace('    Error2:\n', '').replace('    Error:\n', '')
        return s
    c('aom_util/aom_thread.c', thread)
    # TransformationType is in the encoder's flow_estimation.h.
    flow = open(os.path.join(pruned, 'aom_dsp/flow_estimation/flow_estimation.h'), encoding='utf-8').read()
    i = flow.index('enum {\n  IDENTITY')
    enum = '#define MAX_PARAMDIM 6\n\n' + flow[i:flow.index('TransformationType;', i) + len('TransformationType;')] + '\n\n'
    c('av1/common/mv.h', lambda s: s.replace('// Bits of precision used for the model\n', enum + '// Bits of precision used for the model\n', 1))
    shutil.rmtree(os.path.join(pruned, 'aom_dsp', 'flow_estimation'))
    os.remove(os.path.join(pruned, 'aom_util', 'aom_pthread.h'))


# ---------------------------------------------------------------------------
# On the C#, before fixerr.
# ---------------------------------------------------------------------------

def generic():
    for f in all_cs():
        s = read(f)
        # C falls through from one case to the next.
        s2 = re.sub(r'__attribute__\(\(fallthrough\)\);([^\n]*\n\s*)(case \w+|default):', r'goto \2;\1\2:', s)
        s2 = re.sub(r'(case 14: Debug\.Assert\(0[^\n]*\);)(\n\s*(?://.*\n\s*)?default:)', r'\1 goto default;\2', s2)
        # tables of pointers hold them as nint
        s2 = re.sub(r'(Tab\.Ptrs<\w+>\()([^;]*)\);', lambda m: m.group(1) + re.sub(r'\bnull\b', '0', m.group(2)) + ');', s2)
        if s2 != s:
            write(f, s2)
    fixed = {}
    for f in all_cs():
        for m in re.finditer(r'public fixed \w+ (\w+)\[', read(f)):
            fixed[m.group(1)] = f
    for f in all_cs():
        s = read(f)
        # C's adjacent string literals ("a" "b") are one literal.
        s2 = re.sub(r'"([ \t]*\n[ \t]*)"', lambda m: '" +' + m.group(1) + '"', s)
        # assert(0 && "message"), assert(x && "message")
        s2 = re.sub(r'Debug\.Assert\(0 && ("[^"]*")\)', r'Debug.Assert(false, \1)', s2)
        s2 = re.sub(r'Debug\.Assert\(([^;"]*?) &&\s*("[^"]*")\)', r'Debug.Assert(\1, \2)', s2)
        # (*fp)(args): C's explicit dereference of a function pointer.
        s2 = re.sub(r'\(\*\(?(\w+(?:->|\.)[\w.>-]+?)\)?\)\(', r'\1(', s2)

        # memset(&(array), ...): av1_zero's, where C# holds the array as a stackalloc
        # pointer or a fixed buffer, whose name is already its address.
        def rep(m):
            e = m.group(1).strip()
            name = re.search(r'(\w+)$', e)
            if not name:
                return 'memset(&%s,' % e
            name = name.group(1)
            local = re.search(r'\*+ (?:\w+ = [^;]*; *\w+\* )?' + name + r' = stackalloc', s2)
            return 'memset(%s,' % e if (local and e == name) or (e != name and name in fixed) else 'memset(&%s,' % e
        s2 = re.sub(r'memset\(&\(((?:[^()]|\([^()]*\))*)\),', rep, s2)
        # &x->array of a fixed buffer: C#'s & would give the address of a copy of the pointer.
        s2 = re.sub(r'(?<!&)&(?=((?:\w+(?:\[[^\[\]]*\])*(?:->|\.))+)(\w+)\b(?!\s*(?:\[|\.|->|\()))',
                    lambda m: '' if m.group(2) in fixed else '&', s2)
        # sizeof(*(expression)): C# has sizeof(type) only
        out, k = '', 0
        for m in re.finditer(r'sizeof\(\*(?=\()', s2):
            if m.start() < k:
                continue
            d, e = 1, m.end()
            while d:
                d += {'(': 1, ')': -1}.get(s2[e], 0)
                e += 1
            out += s2[k:m.start()] + 'SIZEOF(' + s2[m.end():e]
            k = e
        s2 = out + s2[k:]
        s2 = re.sub(r'sizeof\([\w>.-]*\berror(?:\.|->)detail\)', 'ARG_ERR_MSG_MAX_LEN', s2)
        if s2 != s:
            write(f, s2)


def fn_tables():
    """Tables of function pointers are nint (C# has no generic function pointer element):
    each use casts the element back."""
    for f in all_cs():
        s = read(f)
        for typ, name in [(m.group(2), m.group(1)) for m in re.finditer(r'(\w+) = Tab\.Make<\S+, nint>\(   // fn table of (\w+)', s)]:
            i = s.index(name + ' = Tab.Make')
            i = s.index(');\n', i)
            tail = re.sub(r'(?<![\w>./(])' + name + r'((?:\[[^\[\]]*\])+)', lambda m: '((%s)%s%s)' % (typ, name, m.group(1)), s[i:])
            s = s[:i] + tail
        write(f, s)


def api():
    sub('aom/aom_codec_internal.cs', 'namespace SIPSorcery.AV1;', 'namespace SIPSorcery.AV1;')
    append('aom/aom_codec.cs', '''
internal static unsafe partial class aom_codec
{
    internal const int ARG_ERR_MSG_MAX_LEN = 200;   // common/args_helper.h

    // Hand-written: aom_codec.c's set_error, aom_set_error and aom_internal_error. C#'s
    // params stand for C's variable arguments, and an exception for its longjmp.
    private static void set_error(aom_internal_error_info* info, aom_codec_err_t error, string fmt, object[] ap)
    {
        info->error_code = error;
        info->has_detail = 0;
        if (fmt != null)
        {
            info->has_detail = 1;
            vsnprintf(info->detail, ARG_ERR_MSG_MAX_LEN - 1, fmt, ap);
            info->detail[ARG_ERR_MSG_MAX_LEN - 1] = 0;
        }
    }

    internal static void aom_set_error(aom_internal_error_info* info, aom_codec_err_t error, string fmt, params object[] args)
    {
        set_error(info, error, fmt, args);
        Debug.Assert(info->setjmp == 0);
    }

    internal static void aom_internal_error(aom_internal_error_info* info, aom_codec_err_t error, string fmt, params object[] args)
    {
        set_error(info, error, fmt, args);
        if (info->setjmp != 0)
        {
            throw new AomInternalError(info);
        }
    }
}
''')
    # aom_image.h: the plane #defines sit inside struct aom_image.
    s = read('aom/aom_image.cs')
    s = re.sub(r'    // TODO\(c2cs\) field: #define AOM_PLANE_PACKED.*\n', '    public P3<byte> planes;   // pointer to the top left pixel for each plane\n', s)
    s = s.replace('    // ---- aom_image.h ----\n', '''    // ---- aom_image.h ----

    // Image data pointers (defined inside struct aom_image in C).
    internal const int AOM_PLANE_PACKED = 0;   // To be used for all packed formats
    internal const int AOM_PLANE_Y = 0;        // Y (Luminance) plane
    internal const int AOM_PLANE_U = 1;        // U (Chroma) plane
    internal const int AOM_PLANE_V = 2;        // V (Chroma) plane
''', 1)
    write('aom/aom_image.cs', s)
    note = ('    // AOM_CTRL_USE_TYPE(...) declarations (typed aom_codec_control wrappers per control id)\n'
            '    // are not ported; callers use aom_codec_control(ctx, id, (nint)arg).\n')
    for f in ('aom/aom.cs', 'aom/aomdx.cs'):
        resub(f, r'    // TODO\(c2cs\) top-level: AOM_CTRL_USE_TYPE.*\n', note, count=1)
        resub(f, r'    // TODO\(c2cs\) top-level: AOM_CTRL_USE_TYPE.*\n', '', must=False)


def common():
    # const struct { PARTITION_CONTEXT above, left; } partition_context_lookup[]: an
    # anonymous struct table.
    s = read('common/common_data.cs')
    m = re.search(r'    // TODO\(c2cs\) top-level: static const struct \{ PARTITION_CONTEXT above; PARTITION_CONTEXT left; \} partition_context_lookup\[BLOCK_SIZES_ALL\] = \{(.*)\};\n', s)
    nums = re.findall(r'\d+', m.group(1))
    assert len(nums) == 44, nums
    s = (s[:m.start()] + '    // C: static const struct { PARTITION_CONTEXT above, left; } partition_context_lookup[BLOCK_SIZES_ALL]\n'
         '    internal static readonly partition_context_pair* partition_context_lookup = Tab.Make<partition_context_pair, byte>(\n        '
         + ', '.join(nums) + ');\n' + s[m.end():])
    s = s.rstrip('\n') + '\n\ninternal struct partition_context_pair\n{\n    public PARTITION_CONTEXT above;\n    public PARTITION_CONTEXT left;\n}\n'
    write('common/common_data.cs', s)


    s = read('aom_scale/yv12config.cs')
    s = s.replace('    public byte* v_buffer;', '    public uint8_t* v_buffer;')
    m = re.search(r'    public (?:uint8_t|byte)\* v_buffer;.*\n', s)
    s = s[:m.end()] + '''
    // The arrays C has in unions with the fields above: [0] is luma, [1] and [2] chroma. A
    // YV12_BUFFER_CONFIG is always in native memory or on the stack, so the pointers hold.
    public int* widths { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_width); }
    public int* heights { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_height); }
    public int* crop_widths { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_crop_width); }
    public int* crop_heights { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_crop_height); }
    public int* strides { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_stride); }
    public uint8_t** buffers { [MethodImpl(MethodImplOptions.AggressiveInlining)] get { fixed (uint8_t** p = &y_buffer) { return p; } } }

''' + s[m.end():]
    write('aom_scale/yv12config.cs', s)
    sub('common/av1_common_int.cs', 'P3<ENTROPY_CONTEXT*> entropy', 'PP3<ENTROPY_CONTEXT> entropy')
    # Tables of function pointers filled at run time.
    s = read('common/reconintra.cs')
    s = s.replace('A19<intra_pred_fn>', 'A19<nint>')
    s = re.sub(r'^(\s+(?:dc_)?pred(?:\[\w+\])+ = )(\w+);', r'\1(nint)((intra_pred_fn)(&\2));', s, flags=re.M)
    s = re.sub(r'(?<!\w)((?:dc_pred\[n_left_px > 0\]\[n_top_px > 0\]|pred\[\w+\])\[tx_size\])\(', r'((intra_pred_fn)\1)(', s)
    write('common/reconintra.cs', s)


    sub('decoder/detokenize.cs', '@params.map_cdf = plane ? xd->tile_ctx->palette_uv_color_index_cdf', '@params.map_cdf = plane ? &xd->tile_ctx->palette_uv_color_index_cdf[0]')
    sub('decoder/detokenize.cs', ': xd->tile_ctx->palette_y_color_index_cdf;', ': &xd->tile_ctx->palette_y_color_index_cdf[0];')
    s = read('av1_dx_iface.cs')
    s = s.replace('        p[0].dec = decoder_peek_si;\n', ''.join('        p[0].dec.%s = &decoder_%s;\n' % (x, y) for x, y in (
        ('peek_si', 'peek_si'), ('get_si', 'get_si'), ('decode', 'decode'), ('get_frame', 'get_frame'), ('set_fb_fn', 'set_fb_fn'))))
    write('av1_dx_iface.cs', s)


def pre():
    common()
    generic()
    fn_tables()
    api()


def post():
    pass
