#!/usr/bin/env python3
"""c2cs.py - mechanical first pass of the libvpx C -> C# port.

Translates pruned libvpx C (after prune.py) into C# that follows
diary/.../conventions.md: one static unsafe partial class per C file pair,
C names kept, enums/#defines as const int, structs with fixed buffers /
inline arrays, static const tables in native memory (Tab), locals arrays as
stackalloc. What it cannot decide (int/bool truthiness, implicit narrowing,
method-group addresses) is left for the C# compiler to report and fixerr.py
to patch; what neither can do is marked with a TODO(c2cs) comment.

Usage:
  c2cs.py scan <pruned_dir> <registry.json>
  c2cs.py tr <registry.json> <out.cs> <class> <file.h|file.c>...
  c2cs.py aliases <registry.json> <out.cs>
"""
import json
import os
import re
import sys

# Which port this is: SIPSorcery.VP9, or SIPSorcery.VP8 with PORT_CODEC=VP8 in the environment
# (thirdparty/libvpx-vp8-dotnet-port, whose own port.py and patches.py use these tools).
CODEC = os.environ.get('PORT_CODEC', 'VP9')
NS = 'SIPSorcery.' + CODEC

# --------------------------------------------------------------------------
# Lexer
# --------------------------------------------------------------------------

PUNCTS = ['<<=', '>>=', '...', '->', '++', '--', '<<', '>>', '<=', '>=', '==',
          '!=', '&&', '||', '+=', '-=', '*=', '/=', '%=', '&=', '|=', '^=',
          '##']
TOK_RE = re.compile(r'''
  (?P<ws>[ \t\r\n]+|\\\n)
 |(?P<comment>/\*.*?\*/|//[^\n]*)
 |(?P<string>"(?:\\.|[^"\\\n])*")
 |(?P<char>'(?:\\.|[^'\\\n])+')
 |(?P<num>(?:0[xX][0-9a-fA-F]+|(?:\d+\.\d*|\.\d+|\d+)(?:[eE][+-]?\d+)?)[uUlLfF]*)
 |(?P<ident>[A-Za-z_][A-Za-z0-9_]*)
 |(?P<punct>''' + '|'.join(re.escape(p) for p in PUNCTS) + r'''|[{}()\[\];,.<>+\-*/%&|^!~?:=#])
''', re.X | re.S)


class Tok:
    __slots__ = ('k', 't')

    def __init__(self, k, t):
        self.k = k
        self.t = t

    def __repr__(self):
        return '%s:%r' % (self.k, self.t)


def lex(src):
    """Tokens; preprocessor lines are one 'pp' token each (continuations joined)."""
    toks = []
    i = 0
    n = len(src)
    at_line_start = True
    while i < n:
        if at_line_start:
            m = re.match(r'[ \t]*#', src[i:])
            if m:
                j = i
                while True:
                    e = src.find('\n', j)
                    if e < 0:
                        e = n
                        break
                    if e > 0 and src[e - 1] == '\\':
                        j = e + 1
                        continue
                    break
                toks.append(Tok('pp', src[i:e]))
                i = e
                at_line_start = False
                continue
        m = TOK_RE.match(src, i)
        if not m:
            raise SystemExit('lex error at %r' % src[i:i + 40])
        k = m.lastgroup
        t = m.group(k)
        toks.append(Tok(k, t))
        i = m.end()
        if k == 'ws':
            at_line_start = '\n' in t
        elif k == 'comment' and t.startswith('//'):
            at_line_start = False
        else:
            at_line_start = False
    return toks


def sig(toks):
    """Indices of significant (non ws/comment) tokens."""
    return [i for i, t in enumerate(toks) if t.k not in ('ws', 'comment')]


def text(toks):
    return ''.join(t.t for t in toks)


# --------------------------------------------------------------------------
# Registry (scan)
# --------------------------------------------------------------------------

C_BASE = {
    'int': 'int', 'unsigned': 'uint', 'signed': 'int', 'short': 'short',
    'char': 'byte', 'long': 'int', 'float': 'float', 'double': 'double',
    'void': 'void', 'bool': 'bool', '_Bool': 'bool',
}
ALIAS_BASE = {
    'int8_t': 'sbyte', 'uint8_t': 'byte', 'int16_t': 'short', 'uint16_t': 'ushort',
    'int32_t': 'int', 'uint32_t': 'uint', 'int64_t': 'long', 'uint64_t': 'ulong',
    'size_t': 'nuint', 'ptrdiff_t': 'nint', 'intptr_t': 'nint', 'uintptr_t': 'nuint',
    'tran_high_t': 'int', 'tran_low_t': 'short', 'tran_coef_t': 'short',
    'vpx_prob': 'byte', 'vpx_tree_index': 'sbyte', 'BD_VALUE': 'nuint',
    'vpx_codec_err_t': 'int', 'vpx_bit_depth_t': 'int', 'vpx_img_fmt_t': 'int',
    'vpx_color_space_t': 'int', 'vpx_color_range_t': 'int', 'vpx_codec_caps_t': 'int',
    'vpx_codec_flags_t': 'int', 'vpx_codec_pts_t': 'long',
    'vpx_codec_frame_flags_t': 'uint', 'vpx_codec_er_flags_t': 'uint',
    'vpx_enc_frame_flags_t': 'int', 'vpx_enc_deadline_t': 'uint',
    'vpx_atomic_int': 'vpx_atomic_int', 'pthread_t': 'pthread_t', 'vp8_sem_t': 'vp8_sem_t',   # VP8's threading.cs
    'FILE': 'void', 'va_list': 'nint', 'jmp_buf': 'int',
}
if CODEC == 'AV1':
    ALIAS_BASE = {k: v for k, v in ALIAS_BASE.items() if not k.startswith(('vpx_', 'vp8_', 'BD_'))}
    ALIAS_BASE.update({
        'tran_high_t': 'long', 'tran_low_t': 'int', 'aom_codec_pts_t': 'long',
        'pthread_t': 'pthread_t', 'pthread_mutex_t': 'pthread_mutex_t', 'pthread_cond_t': 'pthread_cond_t',
    })
PRIM = {'sbyte', 'byte', 'short', 'ushort', 'int', 'uint', 'long', 'ulong',
        'float', 'double', 'bool', 'nint', 'nuint', 'char'}
CS_KEYWORDS = {
    'abstract', 'as', 'base', 'bool', 'byte', 'checked', 'class', 'decimal',
    'delegate', 'event', 'explicit', 'extern', 'finally', 'fixed', 'foreach',
    'implicit', 'in', 'interface', 'internal', 'is', 'lock', 'namespace', 'new',
    'null', 'object', 'operator', 'out', 'override', 'params', 'private',
    'protected', 'public', 'readonly', 'ref', 'sbyte', 'sealed', 'stackalloc',
    'string', 'this', 'throw', 'try', 'typeof', 'uint', 'ulong', 'unchecked',
    'ushort', 'using', 'virtual', 'checked', 'lock', 'catch', 'decimal', 'object',
    'value', 'var', 'when', 'where', 'yield', 'async', 'await', 'dynamic',
    'nameof', 'global', 'partial', 'get', 'set', 'add', 'remove', 'record',
}
# 'value', 'var', 'get' ... are contextual; only the reserved ones need '@'.
CS_RESERVED = {
    'abstract', 'as', 'base', 'checked', 'class', 'decimal', 'delegate', 'event',
    'explicit', 'extern', 'finally', 'fixed', 'foreach', 'implicit', 'in',
    'interface', 'internal', 'is', 'lock', 'namespace', 'new', 'object',
    'operator', 'out', 'override', 'params', 'private', 'protected', 'public',
    'readonly', 'ref', 'sealed', 'stackalloc', 'string', 'this', 'throw', 'try',
    'typeof', 'unchecked', 'using', 'virtual', 'catch', 'byte', 'sbyte', 'ushort',
    'uint', 'ulong', 'object', 'base', 'lock',
}


class Registry:
    def __init__(self, d=None):
        d = d or {}
        self.consts = d.get('consts', {})      # name -> {'expr','type','val','file'}
        self.typedefs = d.get('typedefs', {})  # name -> C# type text (resolved base)
        self.structs = d.get('structs', {})    # cs name -> {'fields': [[name,type,dims]], 'union': bool, 'file'}
        self.struct_alias = d.get('struct_alias', {})  # tag -> cs name
        self.fnptr = d.get('fnptr', {})        # typedef name -> delegate* text (base types)
        self.fntype = d.get('fntype', {})      # function (non-pointer) typedefs -> delegate* text
        self.macros = d.get('macros', {})      # name -> {'params': [..] or None, 'body', 'file'}
        self.funcs = d.get('funcs', {})        # name -> file
        self.globals = d.get('globals', {})    # name -> [type, [dims]]

    def dump(self):
        return {'consts': self.consts, 'typedefs': self.typedefs, 'structs': self.structs,
                'struct_alias': self.struct_alias, 'fnptr': self.fnptr, 'fntype': self.fntype,
                'macros': self.macros, 'funcs': self.funcs, 'globals': self.globals}

    def is_type_name(self, name):
        return (name in ALIAS_BASE or name in self.typedefs or name in self.structs or
                name in self.struct_alias or name in self.fnptr or name in self.fntype or
                name in C_BASE)

    def resolve_base(self, name, depth=0):
        """A typedef name to its .NET type text (for alias targets and fixed buffers)."""
        if depth > 20:
            return name
        if name in ALIAS_BASE:
            return ALIAS_BASE[name]
        if name in C_BASE:
            return C_BASE[name]
        if name in self.fnptr:
            return self.fnptr[name]
        if name in self.typedefs:
            t = self.typedefs[name]
            m = re.match(r'^([A-Za-z_]\w*)(\**)$', t)
            if m and m.group(1) != name:
                return self.resolve_base(m.group(1), depth + 1) + m.group(2)
            return t
        if name in self.struct_alias:
            return NS + '.' + self.struct_alias[name]
        if name in self.structs:
            return NS + '.' + name
        return name

    def is_struct(self, name):
        if name in self.structs or name in self.struct_alias:
            return True
        if name in self.typedefs:
            t = self.typedefs[name]
            return t in self.structs or t in self.struct_alias
        return False

    def struct_of(self, name):
        if name in self.structs:
            return name
        if name in self.struct_alias:
            return self.struct_alias[name]
        if name in self.typedefs:
            t = self.typedefs[name]
            return self.struct_of(t) if t != name else None
        return None


def eval_const(expr, reg, depth=0):
    """Numeric value of a C constant expression, or None."""
    if depth > 30:
        return None
    if any(m.group(1) in reg.macros and reg.macros[m.group(1)]['params'] is not None
           for m in re.finditer(r'\b([A-Za-z_]\w*)\(', expr)):
        # a dimension such as CDF_SIZE(MV_CLASSES)
        expr = text(expand_macros(lex(expr), reg, {}, True)[0])
    e = expr
    e = re.sub(r'\b(0[xX][0-9a-fA-F]+|\d+)([uUlL]+)\b', r'\1', e)
    e = re.sub(r'\((?:const\s+)?(?:unsigned\s+)?(?:int|char|short|long|int8_t|uint8_t|int16_t|uint16_t|int32_t|uint32_t|int64_t|uint64_t|BLOCK_SIZE|TX_SIZE|PREDICTION_MODE|vpx_prob|INTERP_FILTER|MV_REFERENCE_FRAME|TX_TYPE|aom_cdf_prob|tran_low_t)\)', '', e)

    def rep(m):
        n = m.group(0)
        if n in reg.consts:
            v = reg.consts[n].get('val')
            if v is None:
                v = eval_const(reg.consts[n]['expr'], reg, depth + 1)
            if v is None:
                raise KeyError(n)
            return '(%d)' % v if isinstance(v, int) else '(%r)' % v
        raise KeyError(n)
    try:
        e2 = re.sub(r'(?<![\w.])[A-Za-z_]\w*', rep, e)
        e2 = e2.replace('&&', ' and ').replace('||', ' or ')
        e2 = re.sub(r'(?<![=!<>])!(?!=)', ' not ', e2)
        e2 = e2.replace('/', '//')
        v = eval(e2, {}, {})
        if isinstance(v, bool):
            v = int(v)
        return v
    except Exception:
        return None


def split_top(toks, sep=','):
    """Split significant token list at top-level separators."""
    out = [[]]
    depth = 0
    for t in toks:
        if t.t in ('(', '[', '{'):
            depth += 1
        elif t.t in (')', ']', '}'):
            depth -= 1
        if depth == 0 and t.t == sep and t.k == 'punct':
            out.append([])
        else:
            out[-1].append(t)
    return out


def strip_ws(toks):
    return [t for t in toks if t.k not in ('ws', 'comment')]


def items_of(toks):
    """Top-level items: list of (kind, tokens) kind in pp, comment, ws, decl, func."""
    items = []
    i = 0
    n = len(toks)
    while i < n:
        t = toks[i]
        if t.k in ('ws', 'comment', 'pp'):
            items.append((t.k, [t]))
            i += 1
            continue
        # gather until ';' at depth 0, or a '{...}' that closes a function body
        j = i
        depth = 0
        saw_paren_close = False
        kind = 'decl'
        while j < n:
            u = toks[j]
            if u.k in ('ws', 'comment'):
                j += 1
                continue
            if u.t in ('(', '['):
                depth += 1
            elif u.t in (')', ']'):
                depth -= 1
                if depth == 0 and u.t == ')':
                    saw_paren_close = True
            elif u.t == '{':
                if depth == 0:
                    # function body if the previous significant token is ')'
                    k = j - 1
                    while k >= i and toks[k].k in ('ws', 'comment'):
                        k -= 1
                    if toks[k].t == ')' and not is_initializer(toks, i, j):
                        kind = 'func'
                        # find matching brace
                        d = 0
                        while j < n:
                            if toks[j].t == '{':
                                d += 1
                            elif toks[j].t == '}':
                                d -= 1
                                if d == 0:
                                    break
                            j += 1
                        j += 1
                        break
                depth += 1
            elif u.t == '}':
                depth -= 1
            elif u.t == ';' and depth == 0:
                j += 1
                break
            j += 1
        items.append((kind, toks[i:j]))
        i = j
    return items


def is_initializer(toks, i, j):
    """True if a '{' at j follows '=' (aggregate initializer), scanning back."""
    k = j - 1
    while k >= i:
        if toks[k].t == '=':
            return True
        k -= 1
    return False


class Decl:
    """A parsed declaration: base type tokens + declarators."""

    def __init__(self):
        self.storage = set()   # static, extern, typedef, const(top)
        self.base = None       # base type name text (C# alias or struct name)
        self.base_c = ''       # original C spelling
        self.decls = []        # list of dict(name, stars, dims[list of tok lists], init toks, fnptr)


TYPE_WORDS = {'unsigned', 'signed', 'int', 'char', 'short', 'long', 'float', 'double',
              'void', 'bool', '_Bool'}
QUALS = {'const', 'volatile', 'register', 'restrict', '__restrict', 'INLINE', 'inline',
         '__inline', 'static', 'extern', 'typedef', 'VPX_UNUSED',
         # sanitizer attributes (empty under MSVC)
         'VPX_NO_UNSIGNED_OVERFLOW_CHECK', 'VPX_NO_UNSIGNED_SHIFT_CHECK', 'VPX_NO_SIGNED_OVERFLOW_CHECK',
         # libaom's
         'AOM_FORCE_INLINE', '__forceinline', 'AOM_NOINLINE', 'AOM_INLINE', 'OD_WARN_UNUSED_RESULT', 'CLANG_ANALYZER_NORETURN'}


def parse_base_type(s, k, reg):
    """Parse type specifiers starting at sig-token index k. Returns (cs_type, c_text, next_k, storage)."""
    words = []
    storage = set()
    named = None
    while k < len(s):
        t = s[k].t
        if t in QUALS:
            if t in ('static', 'extern', 'typedef', 'const'):
                storage.add(t)
            k += 1
            continue
        if t in TYPE_WORDS:
            words.append(t)
            k += 1
            continue
        if t in ('struct', 'union', 'enum') and k + 1 < len(s) and s[k + 1].k == 'ident':
            named = s[k + 1].t
            if t == 'enum':
                named = '__enum__' + named
            k += 2
            continue
        if s[k].k == 'ident' and not words and named is None and reg.is_type_name(t):
            named = t
            k += 1
            continue
        break
    if named is not None:
        if named.startswith('__enum__'):
            nm = named[8:]
            return (nm if nm in reg.typedefs else 'int'), named, k, storage
        if named in reg.struct_alias:
            return reg.struct_alias[named], named, k, storage
        return named, named, k, storage
    if not words:
        return None, '', k, storage
    w = words
    if 'unsigned' in w:
        if 'char' in w:
            cs = 'byte'
        elif 'short' in w:
            cs = 'ushort'
        elif w.count('long') >= 2:
            cs = 'ulong'
        else:
            cs = 'uint'
    elif 'signed' in w and 'char' in w:
        cs = 'sbyte'
    elif 'char' in w:
        cs = 'byte'
    elif 'short' in w:
        cs = 'short'
    elif w.count('long') >= 2:
        cs = 'long'
    elif 'long' in w and 'double' in w:
        cs = 'double'
    elif 'long' in w:
        cs = 'int'
    elif 'float' in w:
        cs = 'float'
    elif 'double' in w:
        cs = 'double'
    elif 'void' in w:
        cs = 'void'
    elif 'bool' in w or '_Bool' in w:
        cs = 'bool'
    else:
        cs = 'int'
    return cs, ' '.join(w), k, storage


def parse_declarators(s, k, end, reg):
    """Parse declarators in s[k:end]. Returns list of dicts."""
    out = []
    parts = split_top(s[k:end])
    for p in parts:
        if not p:
            continue
        d = {'name': None, 'stars': 0, 'dims': [], 'init': None, 'fn': None, 'bits': None}
        i = 0
        while i < len(p) and p[i].t in ('*', 'const', 'restrict', '__restrict', 'volatile'):
            if p[i].t == '*':
                d['stars'] += 1
            i += 1
        if i < len(p) and p[i].t == '(':
            # function pointer: ( * name ) ( params )   or ( * name [N] ) (params)
            j = i + 1
            inner_stars = 0
            while j < len(p) and p[j].t in ('*', 'const'):
                if p[j].t == '*':
                    inner_stars += 1
                j += 1
            if j < len(p) and p[j].k == 'ident':
                d['name'] = p[j].t
                j += 1
                while j < len(p) and p[j].t == '[':
                    e = match(p, j)
                    d['dims'].append(p[j + 1:e])
                    j = e + 1
                if j < len(p) and p[j].t == ')':
                    j += 1
                    if j < len(p) and p[j].t == '(':
                        e = match(p, j)
                        d['fn'] = {'params': p[j + 1:e], 'inner_stars': inner_stars}
                        j = e + 1
                    elif inner_stars and j < len(p) and p[j].t == '[':
                        # pointer to array: T (*name)[N]
                        dims = []
                        while j < len(p) and p[j].t == '[':
                            e = match(p, j)
                            dims.append(p[j + 1:e])
                            j = e + 1
                        d['ptr_to_array'] = dims
                        d['stars'] += inner_stars
            i = j
        elif i < len(p) and p[i].k == 'ident':
            d['name'] = p[i].t
            i += 1
            if i < len(p) and p[i].t == '(':
                # function declaration
                e = match(p, i)
                d['proto'] = p[i + 1:e]
                i = e + 1
            while i < len(p) and p[i].t == '[':
                e = match(p, i)
                d['dims'].append(p[i + 1:e])
                i = e + 1
        if i < len(p) and p[i].t == ':':
            d['bits'] = p[i + 1:]
            i = len(p)
        if i < len(p) and p[i].t == '=':
            d['init'] = p[i + 1:]
        out.append(d)
    return out


def match(s, i):
    """Index of the bracket matching s[i]."""
    o = s[i].t
    c = {'(': ')', '[': ']', '{': '}'}[o]
    d = 0
    for j in range(i, len(s)):
        if s[j].t == o:
            d += 1
        elif s[j].t == c:
            d -= 1
            if d == 0:
                return j
    raise SystemExit('unbalanced at %s' % text(s[i:i + 10]))


def cs_param_list(ptoks, reg, base_types=False):
    """C parameter tokens -> list of (type text, name)."""
    s = strip_ws(ptoks)
    if not s or (len(s) == 1 and s[0].t == 'void'):
        return []
    res = []
    for p in split_top(s):
        if p and p[0].t == '...':
            res.append(('params object[]', 'args'))
            continue
        bt, _, k, _ = parse_base_type(p, 0, reg)
        if bt is None:
            res.append(('/*TODO(c2cs) param*/int', text(p)))
            continue
        ds = parse_declarators(p, k, len(p), reg)
        d = ds[0] if ds else {'name': None, 'stars': 0, 'dims': [], 'fn': None}
        t = type_text(bt, d, reg, base_types=base_types, param=True)
        res.append((t, d['name'] or ''))
    return res


def fn_ptr_text(ret_bt, ret_stars, params, reg):
    ps = cs_param_list(params, reg, base_types=True)
    r = reg.resolve_base(ret_bt) + '*' * ret_stars
    types = [t for t, _ in ps] + [r]
    return 'delegate*<' + ', '.join(types) + '>'


def type_text(bt, d, reg, base_types=False, param=False):
    """C# type text for base type + declarator (pointer stars, arrays as pointers for params)."""
    if d.get('fn'):
        inner = d['fn']['inner_stars']
        t = fn_ptr_text(bt, d['stars'], d['fn']['params'], reg)
        # pointer to function pointer
        if inner > 1:
            t = 'void' + '*' * (inner - 1) + '/*TODO(c2cs) fnptr ptr*/'
        return t
    b = reg.resolve_base(bt) if base_types else bt
    stars = d['stars']
    if bt in reg.fntype:
        b = reg.fntype[bt]
        stars = max(0, stars - 1)
    if base_types and bt in reg.fnptr:
        b = reg.fnptr[bt]
    if d.get('ptr_to_array'):
        dims = d['ptr_to_array']
        inner = b
        for dm in reversed(dims):
            n = eval_const(text(dm), reg)
            inner = inline_type(inner, n, reg)
        return inner + '*' * stars
    if param and d['dims']:
        # arrays as parameters decay to pointers; inner dims stay arrays
        inner = b + '*' * stars
        for dm in reversed(d['dims'][1:]):
            n = eval_const(text(dm), reg)
            inner = inline_type(inner, n, reg)
        return inner + '*'
    return b + '*' * stars


NEEDED_A = set()
NEEDED_P = set()


def inline_type(elem, n, reg):
    if n is None:
        return 'A0<%s>/*TODO(c2cs) dim*/' % elem
    if elem.endswith('*'):
        NEEDED_P.add(n)
        return 'P%d<%s>' % (n, elem[:-1])
    NEEDED_A.add(n)
    return 'A%d<%s>' % (n, elem)


def scan_file(path, rel, reg):
    src = open(path, encoding='utf-8', errors='replace').read()
    toks = lex(src)
    # macros
    for t in toks:
        if t.k == 'pp':
            m = re.match(r'\s*#\s*define\s+([A-Za-z_]\w*)(\(([^)]*)\))?\s*(.*)$', t.t, re.S)
            if m:
                name = m.group(1)
                body = m.group(4).replace('\\\n', '\n')
                body = re.sub(r'/\*.*?\*/', '', body, flags=re.S)
                body = re.sub(r'//[^\n]*', '', body).strip()
                params = None
                if m.group(2) is not None:
                    params = [x.strip() for x in m.group(3).split(',') if x.strip()]
                if re.match(r'^VPX_\w+_H_$|^VP9_\w+_H_$|^AOM_\w+_H_$', name):
                    continue
                if params is None and body and re.match(r'^[\s\w()+\-*/<>|&~^?:.,]+$', body) \
                        and not re.search(r'->', body):
                    reg.consts[name] = {'expr': body, 'file': rel, 'macro': True}
                else:
                    reg.macros[name] = {'params': params, 'body': body, 'file': rel}
    s = [toks[i] for i in sig(toks) if toks[i].k != 'pp']
    k = 0
    pending_typedef_names = []
    while k < len(s):
        # find next top-level statement
        j = k
        depth = 0
        while j < len(s):
            if s[j].t in ('(', '[', '{'):
                depth += 1
            elif s[j].t in (')', ']', '}'):
                depth -= 1
                if depth == 0 and s[j].t == '}' and _is_func(s[k:j + 1]):
                    break
            elif s[j].t == ';' and depth == 0:
                break
            j += 1
        st = s[k:j + 1]
        scan_stmt(st, rel, reg)
        k = j + 1


def _is_type_tail(s, j):
    return s[j].k == 'ident' or s[j].t == '*'


def _is_func(st):
    # ... ) { ... }  with no '=' before the first '{'
    for i, t in enumerate(st):
        if t.t == '{':
            return i > 0 and st[i - 1].t == ')' and not any(x.t == '=' for x in st[:i])
        if t.t == '=':
            return False
    return False


def scan_stmt(st, rel, reg):
    if not st:
        return
    if _is_func(st):
        # function definition: name is the ident before the first '(' at depth 0
        for i, t in enumerate(st):
            if t.t == '(':
                if i > 0 and st[i - 1].k == 'ident':
                    reg.funcs[st[i - 1].t] = rel
                break
        return
    is_typedef = st[0].t == 'typedef'
    k = 1 if is_typedef else 0
    while k < len(st) and st[k].t in ('const', 'static', 'extern', 'volatile'):
        k += 1
    if k < len(st) and st[k].t in ('struct', 'union', 'enum'):
        kind = st[k].t
        tag = None
        k2 = k + 1
        if k2 < len(st) and st[k2].k == 'ident':
            tag = st[k2].t
            k2 += 1
        if k2 < len(st) and st[k2].t == '{':
            e = match(st, k2)
            body = st[k2 + 1:e]
            rest = st[e + 1:]
            names = [t.t for t in rest if t.k == 'ident']
            if kind == 'enum':
                scan_enum(body, rel, reg)
                tname = names[0] if (is_typedef and names) else tag
                for nm in ([tag] if tag else []) + (names if is_typedef else []):
                    if nm:
                        reg.typedefs.setdefault(nm, 'int')
                return
            csname = names[0] if (is_typedef and names) else tag
            if csname is None:
                return
            fields = scan_fields(body, reg)
            reg.structs[csname] = {'fields': fields, 'union': kind == 'union', 'file': rel}
            if tag and tag != csname:
                reg.struct_alias[tag] = csname
            if is_typedef:
                # typedef struct X {...} X, *PX;
                for i, t in enumerate(rest):
                    if t.k == 'ident' and t.t != csname:
                        stars = 0
                        q = i - 1
                        while q >= 0 and rest[q].t == '*':
                            stars += 1
                            q -= 1
                        reg.typedefs[t.t] = csname + '*' * stars
            return
        if is_typedef and k2 < len(st):
            # typedef struct tag name;
            names = [t.t for t in st[k2:] if t.k == 'ident']
            if names:
                if kind == 'enum':
                    reg.typedefs[names[-1]] = 'int'
                else:
                    reg.typedefs[names[-1]] = tag
                    if tag not in reg.structs:
                        reg.struct_alias.setdefault(tag, names[-1]) if False else None
            return
    if is_typedef:
        bt, _, k3, _ = parse_base_type(st, 1, reg)
        if bt is None and k3 < len(st) and st[k3].k == 'ident':
            bt = st[k3].t
            k3 += 1
        ds = parse_declarators(st, k3, len(st) - 1, reg)
        for d in ds:
            if not d['name']:
                continue
            if d.get('fn') and d['fn'].get('inner_stars', 1) == 0:
                reg.fntype[d['name']] = fn_ptr_text(bt, d['stars'], d['fn']['params'], reg)
            elif d.get('fn'):
                reg.fnptr[d['name']] = fn_ptr_text(bt, d['stars'], d['fn']['params'], reg)
            elif d.get('proto') is not None:
                reg.fntype[d['name']] = fn_ptr_text(bt, d['stars'], d['proto'], reg)
            else:
                t = (bt or 'int') + '*' * d['stars']
                if d.get('ptr_to_array') and CODEC == 'AV1':
                    t = type_text(bt, d, reg)   # typedef T (*MapCdf)[N]
                if d['dims']:
                    dims = [eval_const(text_sp(x), reg) if x else None for x in d['dims']]
                    if dims and dims[0] is None:
                        t = t + '*'
                        dims = dims[1:]
                    if any(x is None for x in dims):
                        t = 'TODO_ARRAY_TYPEDEF'
                    else:
                        for n in reversed(dims):
                            t = inline_type(t, n, reg)
                reg.typedefs[d['name']] = t
        return
    # a global variable or table (for sizeof)
    q = 0
    if st[0].t == 'DECLARE_ALIGNED':
        e = match(st, 1)
        args = split_top(st[2:e])
        if len(args) >= 3:
            st = args[1] + args[2] + st[e + 1:]
    bt, _, k4, _ = parse_base_type(st, 0, reg)
    if bt is None:
        return
    for d in parse_declarators(st, k4, len(st) - 1, reg):
        if d['name'] and d.get('proto') is None and not d.get('fn'):
            init = strip_ws(d['init']) if d.get('init') else None
            braced = 1 if init and init[0].t == '{' else 0
            count = 0
            if braced and d['dims'] and not strip_ws(d['dims'][0]):
                top = [p for p in split_top(init[1:match(init, 0)]) if p]
                sub = 1
                for x in d['dims'][1:]:
                    sub *= eval_const(text_sp(strip_ws(x)), reg) or 1
                count = len(top) if (top and top[0][0].t == '{') or len(d['dims']) == 1 else (len(top) + sub - 1) // sub
            reg.globals[d['name']] = [bt + '*' * d['stars'], [text_sp(x) for x in d['dims']], braced, count]


def scan_enum(body, rel, reg):
    prev = None
    for item in split_top(body):
        if not item:
            continue
        name = item[0].t
        if len(item) > 2 and item[1].t == '=':
            expr = text_sp(item[2:])
        else:
            expr = '0' if prev is None else prev + ' + 1'
        reg.consts[name] = {'expr': expr, 'file': rel, 'enum': True}
        prev = name


def text_sp(ts):
    """Significant tokens joined with C-ish spacing."""
    out = ''
    for i, t in enumerate(ts):
        if i and (t.k in ('ident', 'num') and ts[i - 1].k in ('ident', 'num')):
            out += ' '
        elif i and t.t not in (')', ']', ',', ';', '.', '->', '(', '[', '++', '--') and \
                ts[i - 1].t not in ('(', '[', '.', '->', '!', '~') and \
                not (t.t == '(' and ts[i - 1].k == 'ident'):
            out += ' '
        elif t.t == ',' :
            pass
        out += t.t
        if t.t == ',':
            out += ''
    return re.sub(r',(?=\S)', ', ', out)


def scan_fields(body, reg):
    fields = []
    k = 0
    s = body
    while k < len(s):
        j = k
        depth = 0
        while j < len(s):
            if s[j].t in ('(', '[', '{'):
                depth += 1
            elif s[j].t in (')', ']', '}'):
                depth -= 1
            elif s[j].t == ';' and depth == 0:
                break
            j += 1
        st = s[k:j]
        k = j + 1
        if not st:
            continue
        # nested struct/union definition
        q = 0
        while q < len(st) and st[q].t in ('const', 'volatile'):
            q += 1
        if q < len(st) and st[q].t in ('struct', 'union') and \
                (st[q + 1].t == '{' or (q + 2 < len(st) and st[q + 2].t == '{')):
            b = q + 1 if st[q + 1].t == '{' else q + 2
            e = match(st, b)
            inner = scan_fields(st[b + 1:e], reg)
            names = [t.t for t in st[e + 1:] if t.k == 'ident']
            for nm in names or ['__anon']:
                fields.append([nm, {'nested': inner, 'union': st[q].t == 'union'}, []])
            continue
        if st[0].t == 'DECLARE_ALIGNED':
            e = match(st, 1)
            args = split_top(st[2:e])
            st = args[1] + args[2] + st[e + 1:]
        bt, _, kk, _ = parse_base_type(st, 0, reg)
        if bt is None:
            fields.append(['TODO', text_sp(st), []])
            continue
        for d in parse_declarators(st, kk, len(st), reg):
            if d['fn']:
                fields.append([d['name'], fn_ptr_text(bt, d['stars'], d['fn']['params'], reg),
                               [text_sp(x) for x in d['dims']]])
            else:
                fields.append([d['name'], bt + '*' * d['stars'], [text_sp(x) for x in d['dims']]])
    return fields


def do_scan(root, out):
    reg = Registry()
    files = []
    for dp, _, fns in os.walk(root):
        for fn in fns:
            if fn.endswith(('.h', '.c')):
                p = os.path.join(dp, fn)
                files.append((os.path.relpath(p, root).replace('\\', '/'), p))
    # headers first (two passes so typedef names are known when parsing structs)
    files.sort(key=lambda x: (not x[0].endswith('.h'), x[0]))
    for _ in range(2):
        for rel, p in files:
            scan_file(p, rel, reg)
    for name, c in reg.consts.items():
        c['val'] = eval_const(c['expr'], reg)
    # object-like macros that are not constant expressions are expanded textually
    for name in [n for n, c in reg.consts.items() if c.get('macro') and c['val'] is None]:
        c = reg.consts.pop(name)
        reg.macros[name] = {'params': None, 'body': c['expr'], 'file': c['file']}
    json.dump(reg.dump(), open(out, 'w'), indent=1, sort_keys=True)
    print('consts %d typedefs %d structs %d macros %d funcs %d' % (
        len(reg.consts), len(reg.typedefs), len(reg.structs), len(reg.macros), len(reg.funcs)))


# --------------------------------------------------------------------------
# Macro expansion
# --------------------------------------------------------------------------

# Header macros implemented by hand in C# (called like functions).
KEEP_MACROS = {
    'VPXMIN', 'VPXMAX', 'ROUND_POWER_OF_TWO', 'ROUND64_POWER_OF_TWO', 'ALIGN_POWER_OF_TWO',
    'assert', 'DECLARE_ALIGNED', 'vp9_zero', 'vp9_zero_array', 'UNLIKELY', 'LIKELY',
    'VPX_SWAP', 'NELEMENTS', 'mi_cols_aligned_to_sb', 'CHECK_MEM_ERROR',
    'VPX_CODEC_CONTROL_TYPECHECKED', 'vpx_codec_control', 'VPX_CTRL_USE_TYPE',
    'ROUND_POWER_OF_TWO_SIGNED', 'ROUND64_POWER_OF_TWO_SIGNED', 'ROUNDZ_POWER_OF_TWO',
    'CONVERT_TO_SHORTPTR', 'CONVERT_TO_BYTEPTR', 'VPX_UNUSED', 'UNINITIALIZED_IS_SAFE',
    'ARRAY_SIZE', 'VPX_NO_UNSIGNED_OVERFLOW_CHECK', 'VPX_NO_UNSIGNED_SHIFT_CHECK',
    'VPX_NO_SIGNED_OVERFLOW_CHECK', 'VPX_CODEC_ERROR', 'TPL_DEP_COST_SCALE_LOG2',
    'vp9_foreach_transformed_block_in_plane',
}
if CODEC == 'AV1':
    KEEP_MACROS |= {'AOMMIN', 'AOMMAX', 'AOM_CHECK_MEM_ERROR', 'ROUND_POWER_OF_TWO_64', 'ROUND_POWER_OF_TWO_SIGNED_64',
                    'ALIGN_POWER_OF_TWO_UNSIGNED', 'CEIL_POWER_OF_TWO', 'AOM_CTRL_USE_TYPE', 'aom_codec_control', 'IMPLIES', 'AOM_NOINLINE'}
    KEEP_MACROS -= {'CHECK_MEM_ERROR', 'NELEMENTS', 'ARRAY_SIZE'}


def expand_macros(toks, reg, local_macros, expand_all_header):
    """Expand function-like macros (file-local and header ones not in KEEP_MACROS)."""
    macros = {}
    for name, m in reg.macros.items():
        if name in KEEP_MACROS:
            continue
        if name in local_macros or expand_all_header:
            macros[name] = m
    for name, m in local_macros.items():
        if name not in KEEP_MACROS:
            macros[name] = m
    used = set()

    def body_toks(m):
        return [t for t in lex(m['body'])]

    def expand(ts, forbid, depth=0):
        out = []
        i = 0
        while i < len(ts):
            t = ts[i]
            if t.k == 'ident' and t.t in macros and t.t not in forbid:
                m = macros[t.t]
                if m['params'] is None:
                    used.add(t.t)
                    out.extend(expand(body_toks(m), forbid | {t.t}, depth + 1))
                    i += 1
                    continue
                j = i + 1
                while j < len(ts) and ts[j].k in ('ws', 'comment'):
                    j += 1
                if j < len(ts) and ts[j].t == '(':
                    # collect args
                    d = 0
                    args = [[]]
                    e = j
                    while e < len(ts):
                        u = ts[e]
                        if u.t in ('(', '[', '{'):
                            d += 1
                            if d > 1:
                                args[-1].append(u)
                        elif u.t in (')', ']', '}'):
                            d -= 1
                            if d == 0:
                                break
                            args[-1].append(u)
                        elif u.t == ',' and d == 1:
                            args.append([])
                        else:
                            args[-1].append(u)
                        e += 1
                    params = m['params']
                    if len(args) == 1 and not strip_ws(args[0]) and not params:
                        args = []
                    amap = {}
                    for pi, pn in enumerate(params):
                        if pn == '...':
                            amap['__VA_ARGS__'] = sum([a + [Tok('punct', ',')] for a in args[pi:]], [])[:-1]
                        else:
                            amap[pn] = args[pi] if pi < len(args) else []
                    bt = body_toks(m)
                    res = []
                    q = 0
                    while q < len(bt):
                        b = bt[q]
                        if b.t == '#' and q + 1 < len(bt):
                            r = q + 1
                            while r < len(bt) and bt[r].k == 'ws':
                                r += 1
                            if r < len(bt) and bt[r].t in amap:
                                res.append(Tok('string', '"' + text(strip_ws(amap[bt[r].t])) + '"'))
                                q = r + 1
                                continue
                        if b.k == 'ident' and b.t in amap:
                            # argument: pre-expanded unless adjacent to ##
                            prev_paste = _adj(bt, q, -1) == '##'
                            next_paste = _adj(bt, q, 1) == '##'
                            a = amap[b.t]
                            if not (prev_paste or next_paste):
                                a = expand(a, forbid, depth + 1)
                            res.extend(a)
                            q += 1
                            continue
                        res.append(b)
                        q += 1
                    # token pasting
                    res = paste(res)
                    used.add(t.t)
                    out.extend(expand(res, forbid | {t.t}, depth + 1))
                    i = e + 1
                    continue
            out.append(t)
            i += 1
        return out

    return merge_strings(expand(toks, set())), used


def merge_strings(ts):
    """C adjacent string literal concatenation: "a" "b" -> "ab"."""
    out = []
    for t in ts:
        if t.k == 'string' and t.t.startswith('"'):
            j = len(out) - 1
            while j >= 0 and out[j].k == 'ws':
                j -= 1
            if j >= 0 and out[j].k == 'string' and out[j].t.startswith('"') and out[j].t.endswith('"'):
                del out[j + 1:]
                out[j] = Tok('string', out[j].t[:-1] + t.t[1:])
                continue
        out.append(t)
    return out


def _adj(bt, q, dirn):
    r = q + dirn
    while 0 <= r < len(bt) and bt[r].k == 'ws':
        r += dirn
    return bt[r].t if 0 <= r < len(bt) else None


def paste(res):
    out = []
    i = 0
    while i < len(res):
        t = res[i]
        if t.t == '##':
            # remove ws around, join prev and next
            while out and out[-1].k == 'ws':
                out.pop()
            j = i + 1
            while j < len(res) and res[j].k == 'ws':
                j += 1
            if out and j < len(res):
                joined = out[-1].t + res[j].t
                out[-1] = lex(joined)[0] if lex(joined) else Tok('ident', joined)
                i = j + 1
                continue
            i += 1
            continue
        out.append(t)
        i += 1
    return out


# --------------------------------------------------------------------------
# Translation
# --------------------------------------------------------------------------

class Ctx:
    def __init__(self, reg, cls, is_header):
        self.reg = reg
        self.cls = cls
        self.is_header = is_header
        self.out = []
        self.todos = 0
        self.statics_hoisted = []   # class-level fields from function static locals
        self.local_types = {}       # var -> (type text, dims list of ints or None)
        self.func_name = None
        self.span_of = lambda ts: ts


def ident_out(name):
    if name in CS_RESERVED:
        return '@' + name
    return name


def cs_number(t):
    s = t
    m = re.match(r'^(0[xX][0-9a-fA-F]+|[0-9.]+(?:[eE][+-]?\d+)?)([uUlLfF]*)$', s)
    if not m:
        return s
    num, suf = m.group(1), m.group(2).lower()
    if re.match(r'^0\d+$', num):
        num = str(int(num, 8))
    isfloat = ('.' in num or 'e' in num.lower()) and not num.lower().startswith('0x')
    if isfloat:
        if num.endswith('.'):
            num += '0'
        if num.startswith('.'):
            num = '0' + num
        return num + ('f' if 'f' in suf else '')
    if 'f' in suf and not num.lower().startswith('0x'):
        return num + '.0f'
    u = 'u' in suf
    longs = suf.count('l')
    if longs >= 1 and suf.count('l') >= 2:
        return num + ('UL' if u else 'L')
    if longs == 1:
        return num + ('U' if u else '')
    return num + ('u' if u else '')


def tr_expr_tokens(toks, ctx):
    """Token-level rewrite of an expression/statement fragment (ws kept)."""
    reg = ctx.reg
    out = []
    n = len(toks)
    i = 0
    while i < n:
        t = toks[i]
        if t.k == 'ident':
            nm = t.t
            nxt = _next_sig(toks, i)
            if nm in ('const', 'volatile', 'register', 'INLINE', 'inline', 'restrict', '__restrict'):
                i += 1
                # swallow one following space
                if i < n and toks[i].k == 'ws' and toks[i].t == ' ':
                    i += 1
                continue
            if nm in ('struct', 'union', 'enum') and nxt is not None and toks[nxt].k == 'ident':
                tag = toks[nxt].t
                if nm == 'enum':
                    out.append(Tok('ident', tag if tag in reg.typedefs else 'int'))
                else:
                    out.append(Tok('ident', reg.struct_alias.get(tag, tag)))
                i = nxt + 1
                continue
            if nm == 'NULL':
                out.append(Tok('ident', 'null'))
                i += 1
                continue
            if nm == 'assert':
                out.append(Tok('ident', 'Debug.Assert'))
                i += 1
                continue
            if nm == 'va_arg' and nxt is not None and toks[nxt].t == '(':
                e = match(toks, nxt)
                parts = split_top(strip_ws(toks[nxt + 1:e]))
                if len(parts) == 2:
                    bt2, _, q, _ = parse_base_type(parts[1], 0, reg)
                    stars = sum(1 for x in parts[1][q:] if x.t == '*')
                    out.append(Tok('ident', '((%s%s)%s)' % (bt2, '*' * stars, text(parts[0]))))
                    i = e + 1
                    continue
            if nm == 'sizeof':
                r = tr_sizeof(toks, i, ctx)
                if r is not None:
                    txt, j = r
                    out.append(Tok('ident', txt))
                    i = j
                    continue
            if nm in ('unsigned', 'signed', 'short', 'long', 'char') or \
                    (nm == 'int' and False):
                # multi-word builtin type
                j = i
                words = []
                while j < n and (toks[j].k == 'ws' or toks[j].t in TYPE_WORDS):
                    if toks[j].t in TYPE_WORDS:
                        words.append(toks[j].t)
                    j += 1
                # back off trailing ws
                while j > i and toks[j - 1].k == 'ws':
                    j -= 1
                fake = [Tok('ident', w) for w in words]
                bt, _, _, _ = parse_base_type(fake, 0, reg)
                out.append(Tok('ident', bt))
                i = j
                continue
            if is_ptr_value(nm, reg) and nm not in getattr(ctx, 'local_types', {}) and                     not (out and out[-1].t in ('.', '->')):
                out.append(Tok('ident', '(*%s)' % ident_out(nm)))
                i += 1
                continue
            out.append(Tok('ident', ident_out(nm)))
            i += 1
            continue
        if t.k == 'num':
            out.append(Tok('num', cs_number(t.t)))
            i += 1
            continue
        if t.k == 'char':
            out.append(Tok('char', '(byte)' + t.t))
            i += 1
            continue
        if t.t == '(':
            # (*fp)(args) -> fp(args) ; (void)x -> drop cast
            j = _next_sig(toks, i)
            if j is not None and toks[j].t == '*':
                k = _next_sig(toks, j)
                if k is not None and toks[k].k == 'ident':
                    l = _next_sig(toks, k)
                    if l is not None and toks[l].t == ')':
                        m2 = _next_sig(toks, l)
                        if m2 is not None and toks[m2].t == '(':
                            out.append(Tok('ident', toks[k].t))
                            i = l + 1
                            continue
            if j is not None and toks[j].t == 'void':
                k = _next_sig(toks, j)
                if k is not None and toks[k].t == ')':
                    # (void) cast
                    i = k + 1
                    while i < n and toks[i].k == 'ws':
                        i += 1
                    out.append(Tok('ident', '_ = '))
                    continue
        if t.k == 'comment' and t.t.startswith('/*') and '*/' in t.t[2:-2]:
            out.append(t)
            i += 1
            continue
        out.append(t)
        i += 1
    return out


def _next_sig(toks, i):
    j = i + 1
    while j < len(toks) and toks[j].k in ('ws', 'comment'):
        j += 1
    return j if j < len(toks) else None


def tr_sizeof(toks, i, ctx):
    """sizeof(type) / sizeof(*p) / sizeof(local) -> C# text, or None to leave as is."""
    reg = ctx.reg
    j = _next_sig(toks, i)
    if j is None:
        return None
    if toks[j].t != '(':
        # sizeof x
        if toks[j].k == 'ident' and toks[j].t in ctx.local_types:
            return sizeof_local(toks[j].t, ctx), j + 1
        return None
    s_idx = []
    d = 0
    k = j
    while k < len(toks):
        if toks[k].t == '(':
            d += 1
        elif toks[k].t == ')':
            d -= 1
            if d == 0:
                break
        k += 1
    inner = strip_ws(toks[j + 1:k])
    end = k + 1
    if not inner:
        return None
    # type?
    bt, _, q, _ = parse_base_type(inner, 0, reg)
    if bt is not None and all(x.t == '*' for x in inner[q:]):
        stars = sum(1 for x in inner[q:] if x.t == '*')
        return 'sizeof(%s%s)' % (bt, '*' * stars), end
    # sizeof(*p) / sizeof(p[0])
    if inner[0].t == '*' and len(inner) == 2 and inner[1].k == 'ident' and inner[1].t in ctx.local_types:
        tt, dims = ctx.local_types[inner[1].t]
        if tt.endswith('*'):
            return 'sizeof(%s)' % tt[:-1], end
    if len(inner) == 4 and inner[0].k == 'ident' and inner[1].t == '[' and inner[3].t == ']' and \
            inner[0].t in ctx.local_types:
        tt, dims = ctx.local_types[inner[0].t]
        if dims:
            return 'sizeof(%s)' % elem_type_of(tt, dims[1:]), end
        if tt.endswith('*'):
            return 'sizeof(%s)' % tt[:-1], end
    if len(inner) == 1 and inner[0].k == 'ident' and inner[0].t in ctx.local_types:
        return sizeof_local(inner[0].t, ctx), end
    r = sizeof_chain(inner, ctx)
    if r is not None:
        return r, end
    return None


def split_type(t):
    m = re.match(r'^(.*?)(\**)$', t.strip())
    return m.group(1), len(m.group(2))


def sizeof_chain(inner, ctx):
    """sizeof(*a->b.c[i]) etc.: walk the struct registry for the type."""
    reg = ctx.reg
    i = 0
    derefs = 0
    while i < len(inner) and inner[i].t == '*':
        derefs += 1
        i += 1
    if i < len(inner) and inner[i].t == '(' and match(inner, i) == len(inner) - 1:
        inner = inner[:i] + strip_ws(inner[i + 1:-1])   # sizeof(*(a->b))
        while i < len(inner) and inner[i].t == '*':
            derefs += 1
            i += 1
    if i >= len(inner) or inner[i].k != 'ident':
        return None
    name = inner[i].t
    if name in ctx.local_types:
        tt, dims = ctx.local_types[name]
    elif name in reg.globals:
        tt, gd = reg.globals[name][:2]
        g = reg.globals[name]
        dims = [eval_const(x, reg) if x else None for x in gd]
        if dims and dims[0] is None and len(g) > 3 and g[3]:
            dims[0] = g[3]   # x[] = { ... }: the initializer's count
        if any(x is None for x in dims):
            return None
    else:
        return None
    base, stars = split_type(tt)
    dims = list(dims or [])
    i += 1
    while i < len(inner):
        t = inner[i].t
        if t in ('->', '.'):
            if t == '->':
                if dims:
                    dims = dims[1:]
                elif stars:
                    stars -= 1
                else:
                    return None
            if i + 1 >= len(inner) or inner[i + 1].k != 'ident':
                return None
            sname = reg.struct_of(base)
            if sname is None or sname not in reg.structs:
                return None
            f = next((f for f in reg.structs[sname]['fields'] if f[0] == inner[i + 1].t), None)
            if f is None or isinstance(f[1], dict):
                return None
            if f[1].startswith('delegate*'):
                base, stars = 'nint', 0
            else:
                base, stars = split_type(f[1])
                if base in reg.struct_alias:
                    base = reg.struct_alias[base]
            dims = [eval_const(x, reg) for x in f[2]]
            if any(x is None for x in dims):
                return None
            i += 2
            continue
        if t == '[':
            e = match(inner, i)
            if dims:
                dims = dims[1:]
            elif stars:
                stars -= 1
            else:
                return None
            i = e + 1
            continue
        return None
    for _ in range(derefs):
        if dims:
            dims = dims[1:]
        elif stars:
            stars -= 1
        else:
            return None
    elem = base + '*' * stars
    if dims:
        prod = 1
        for x in dims:
            prod *= x
        return '(%d * sizeof(%s))' % (prod, elem)
    return 'sizeof(%s)' % elem


def elem_type_of(base, dims):
    t = base
    for n in reversed(dims):
        t = inline_type(t, n, None)
    return t


def sizeof_local(name, ctx):
    tt, dims = ctx.local_types[name]
    if dims:
        prod = 1
        for x in dims:
            prod *= x if x else 1
        return '(%d * sizeof(%s))' % (prod, tt)
    return 'sizeof(%s)' % tt


def flatten_init(toks, dims, reg):
    """Flatten a (possibly nested, brace-elided) C initializer to scalar texts."""
    s = strip_ws(toks)

    def parse(ts, i):
        # returns (node, next_i); node = list for braces, else tokens list
        if ts[i].t == '{':
            e = match(ts, i)
            inner = ts[i + 1:e]
            items = []
            for part in split_top(inner):
                if not part:
                    continue
                node, _ = parse(part, 0) if part[0].t == '{' else (part, None)
                items.append(node)
            return items, e + 1
        return ts, len(ts)

    node, _ = parse(s, 0)

    def size(ds):
        p = 1
        for x in ds:
            p *= x
        return p

    out = []

    def fill(node, ds):
        # node: list (braced) or token list (scalar)
        if not ds:
            if isinstance(node, list) and node and isinstance(node[0], Tok):
                out.append(node)
            elif isinstance(node, list) and node:
                fill(node[0], ds)
            else:
                out.append([Tok('num', '0')])
            return
        if not (isinstance(node, list) and (not node or not isinstance(node[0], Tok))):
            # scalar where aggregate expected (single scalar braced?)
            out.append(node)
            for _ in range(size(ds) - 1):
                out.append([Tok('num', '0')])
            return
        items = node
        idx = 0
        count = ds[0]
        sub = ds[1:]
        subsize = size(sub)
        k = 0
        while (count is None and idx < len(items)) or (count is not None and k < count):
            if idx >= len(items):
                for _ in range(subsize):
                    out.append([Tok('num', '0')])
            elif isinstance(items[idx], list) and items[idx] and not isinstance(items[idx][0], Tok) \
                    or (isinstance(items[idx], list) and not items[idx]):
                fill(items[idx], sub)
                idx += 1
            else:
                # brace elision: take subsize scalars
                for _ in range(subsize):
                    if idx < len(items) and isinstance(items[idx][0], Tok) if idx < len(items) and items[idx] else False:
                        out.append(items[idx])
                        idx += 1
                    else:
                        out.append([Tok('num', '0')])
            k += 1
        return

    fill(node, dims)
    return out


def type_desc(ftype, dims, reg, depth=0):
    """An initializer shape: ('s',) scalar, ('a', n, elem) array, ('t', [fields]) struct."""
    dims = list(dims)
    td = reg.typedefs.get(ftype) if isinstance(ftype, str) else None
    if td and re.match(r'^A\d+<', td):
        tdims, tbase = parse_inline(td)
        dims += tdims
        ftype = tbase
    sname = reg.struct_of(ftype) if isinstance(ftype, str) and not ftype.endswith('*') else None
    if sname and sname in reg.structs and depth < 8:
        base = ('t', [type_desc(f[1], [eval_const(dm, reg) if isinstance(dm, str) else dm for dm in f[2]], reg, depth + 1)
                      for f in reg.structs[sname]['fields']])
    else:
        base = ('s',)
    for n in reversed(dims):
        base = ('a', n, base)
    return base


def struct_has_arrays(sname, reg):
    return sname in reg.structs and any(f[2] or isinstance(f[1], dict) or
                                        (isinstance(f[1], str) and reg.struct_of(f[1]) in reg.structs)
                                        for f in reg.structs[sname]['fields'])


def is_ptr_value(name, reg):
    """A global struct value (with array members and a brace initializer): the
    C# holds it as a one-element native table, so uses read (*name)."""
    g = reg.globals.get(name)
    if not g or len(g) < 3 or not g[2] or g[1] or g[0].endswith('*'):
        return False
    sname = reg.struct_of(g[0])
    # the same test tr_toplevel_decl uses to emit the one-element table
    return bool(sname) and sname in reg.structs and         any(f[2] or isinstance(f[1], dict) for f in reg.structs[sname]['fields'])


def type_desc_named(ftype, dims, reg, depth=0):
    """type_desc with names: ('s', cstype) | ('a', n, sub) | ('t', [(field, sub)])."""
    dims = list(dims)
    td = reg.typedefs.get(ftype) if isinstance(ftype, str) else None
    if td and re.match(r'^A\d+<', td):
        tdims, tbase = parse_inline(td)
        dims += tdims
        ftype = tbase
    sname = reg.struct_of(ftype) if isinstance(ftype, str) and not ftype.endswith('*') else None
    if sname and sname in reg.structs and depth < 8:
        base = ('t', [(f[0], type_desc_named(f[1], [eval_const(dm, reg) if isinstance(dm, str) else dm for dm in f[2]],
                                             reg, depth + 1))
                      for f in reg.structs[sname]['fields']])
    else:
        base = ('s', ftype)
    for n in reversed(dims):
        base = ('a', n, base)
    return base


def flatten_paths(toks, desc):
    """(path, tokens) for every leaf a C initializer sets, with C's brace
    elision; leaves the initializer leaves out are zero (the table is zeroed)."""
    s = strip_ws(toks)

    def parse(ts):
        if ts and ts[0].t == '{':
            inner = ts[1:match(ts, 0)]
            return [parse(p) for p in split_top(inner) if p]
        return ts

    def braced(n):
        return isinstance(n, list) and (not n or not isinstance(n[0], Tok))

    out = []

    def subs(t, path):
        if t[0] == 'a':
            return [('%s[%d]' % (path, k), t[2]) for k in range(t[1])]
        return [('%s.%s' % (path, ident_out(nm)), st) for nm, st in t[1]]

    def fill(node, t, path):
        if t[0] == 's':
            while braced(node) and node:
                node = node[0]
            if node and not braced(node):
                out.append((path, t[1], node))
            return
        if not braced(node):
            fill_items([node], 0, t, path)
            return
        fill_items(node, 0, t, path)

    def fill_items(items, pos, t, path):
        for p, st in subs(t, path):
            if pos >= len(items):
                return pos
            if braced(items[pos]) or st[0] == 's':
                fill(items[pos], st, p)
                pos += 1
            else:
                pos = fill_items(items, pos, st, p)
        return pos

    fill(parse(s), desc, '')
    return out


def emit_init_table(ctx, vis, sname, name, count, desc, init):
    """A struct table with mixed field types: a native table set leaf by leaf."""
    reg = ctx.reg
    lines = []
    for path, ftype, val in flatten_paths(init, desc):
        v = tr_scalar_list([val], ctx)[0]
        if val and val[0].k == 'string':
            v = 'cstr(%s)' % v
        elif v in ('0', 'null') and isinstance(ftype, str) and (ftype.endswith('*') or ftype.startswith('delegate*')):
            continue
        else:
            base = reg.resolve_base(ftype) if isinstance(ftype, str) else None
            if base in PRIM_TAB:
                v = 'unchecked((%s)(%s))' % (base, v)
        lines.append('        p%s = %s;' % (path, v))
    emit(ctx, '    %s static readonly %s* %s = %s__init();' % (vis, sname, name, name))
    emit(ctx, '')
    emit(ctx, '    private static %s* %s__init()' % (sname, name))
    emit(ctx, '    {')
    emit(ctx, '        %s* p = Tab.Zeroed<%s>(%d);' % (sname, sname, count))
    for l in lines:
        emit(ctx, l)
    emit(ctx, '        return p;')
    emit(ctx, '    }')


def desc_leaves(t):
    if t[0] == 's':
        return 1
    if t[0] == 'a':
        return t[1] * desc_leaves(t[2])
    return sum(desc_leaves(f) for f in t[1])


def flatten_typed(toks, desc):
    """Flatten a C initializer of shape desc (type_desc) to scalar texts in
    memory order, following C's brace elision: a braced item initializes one
    sub-object, an unbraced one starts filling the sub-object's own leaves."""
    s = strip_ws(toks)

    def parse(ts):
        if ts and ts[0].t == '{':
            inner = ts[1:match(ts, 0)]
            return [parse(p) for p in split_top(inner) if p]
        return ts   # token list (a scalar)

    def braced(n):
        return isinstance(n, list) and (not n or not isinstance(n[0], Tok))

    out = []
    zero = [Tok('num', '0')]

    def subs(t):
        if t[0] == 'a':
            return [t[2]] * t[1]
        return t[1]

    def zeros(t):
        out.extend([zero] * desc_leaves(t))

    def fill(node, t):
        if t[0] == 's':
            while braced(node) and node:
                node = node[0]
            out.append(node if node and not braced(node) else zero)
            return
        if not braced(node):
            fill_items([node], 0, t)
            return
        pos = fill_items(node, 0, t)
        if pos < len(node):
            raise SystemExit('flatten_typed: excess initializer items')

    def fill_items(items, pos, t):
        for st in subs(t):
            if pos >= len(items):
                zeros(st)
            elif braced(items[pos]) or st[0] == 's':
                fill(items[pos], st)
                pos += 1
            else:
                pos = fill_items(items, pos, st)
        return pos

    fill(parse(s), desc)
    return out


PRIM_TAB = {'byte': 'U8', 'sbyte': 'I8', 'short': 'I16', 'ushort': 'U16', 'int': 'I32',
            'uint': 'U32', 'long': 'I64', 'ulong': 'U64', 'double': 'F64', 'float': 'F32'}


def parse_inline(t):
    """'A8<A2<int16_t>>' -> ([8, 2], 'int16_t')."""
    dims = []
    while True:
        m = re.match(r'^A(\d+)<(.*)>$', t)
        if not m:
            return dims, t
        dims.append(int(m.group(1)))
        t = m.group(2)


def emit(ctx, s):
    ctx.out.append(s)


def tr_text(toks, ctx):
    return text(tr_expr_tokens(toks, ctx))


def tr_scalar_list(scalars, ctx):
    return [text(tr_expr_tokens(sc, ctx)).strip() for sc in scalars]


def fmt_list(vals, per=16, indent='        '):
    lines = []
    for i in range(0, len(vals), per):
        lines.append(indent + ', '.join(vals[i:i + per]))
    return ',\n'.join(lines)


def tr_toplevel_decl(toks, ctx, leading_comments):
    reg = ctx.reg
    s = strip_ws(toks)
    if not s:
        return
    pos = {id(t): q for q, t in enumerate(toks)}
    ctx.span_of = lambda ts: toks[pos[id(ts[0])]:pos[id(ts[-1])] + 1] if ts and id(ts[0]) in pos and id(ts[-1]) in pos else ts
    if s[0].t == 'typedef' or (s[0].t in ('struct', 'union', 'enum') and len(s) > 2 and
                               (s[1].t == '{' or s[2].t == '{') and s[-1].t == ';' and
                               _no_declarator_after_body(s)):
        tr_typedef(s, ctx)
        return
    if s[0].t == 'DECLARE_ALIGNED':
        e = match(s, 1)
        args = split_top(s[2:e])
        if any(t.t == 'extern' for t in args[1]):
            return
        s = args[1] + args[2] + s[e + 1:]
    if s[0].t == 'extern':
        return
    bt, cbt, k, storage = parse_base_type(s, 0, reg)
    if bt is None:
        emit(ctx, '    // TODO(c2cs) top-level: ' + text_sp(s))
        ctx.todos += 1
        return
    ds = parse_declarators(s, k, len(s) - 1, reg)
    is_static = 'static' in storage
    if 'extern' in storage:
        return
    for d in ds:
        if d.get('proto') is not None:
            continue   # prototype
        if not d['name']:
            continue
        vis = 'private' if (is_static and not ctx.is_header) else 'internal'
        name = ident_out(d['name'])
        if d['dims'] or (d['init'] and strip_ws(d['init']) and strip_ws(d['init'])[0].t == '{' and not reg.is_struct(bt)):
            tr_table(bt, d, ctx, vis, storage)
            continue
        t = type_text(bt, d, reg)
        if d['init']:
            init = strip_ws(d['init'])
            sname = reg.struct_of(bt)
            has_arrays = sname in reg.structs and any(f[2] or isinstance(f[1], dict) for f in reg.structs[sname]['fields'])
            if init and init[0].t == '{' and is_ptr_value(d['name'], reg) and not struct_leaves(sname, reg):
                emit(ctx, '    // C: a %s value; here a pointer to it (uses read (*%s)).' % (bt, name))
                emit_init_table(ctx, vis, sname, name, 1, ('a', 1, type_desc_named(bt, [], reg)), init)
            elif init and init[0].t == '{' and has_arrays and struct_leaves(sname, reg):
                # struct value with array members: a one-element native table
                ltype, nleaves, ptrs = struct_leaves(sname, reg)
                flat = flatten_typed(init, type_desc(bt, [], reg))
                vals = tr_scalar_list(flat, ctx)
                emit(ctx, '    // C: a %s value; here a pointer to it (use *%s for the value).' % (bt, name))
                emit(ctx, '    %s static readonly %s* %s = Tab.Make<%s, %s>(\n%s);' % (
                    vis, sname, name, sname, ltype, fmt_list(vals)))
            elif init and init[0].t == '{':
                emit(ctx, '    %s static %s %s = %s;' % (vis, t, name, struct_init(bt, init, ctx)))
            elif 'const' in storage and d['stars'] == 0 and t in PRIM | set(reg.typedefs) | set(ALIAS_BASE):
                emit(ctx, '    %s const %s %s = %s;' % (vis, t, name, tr_text(ctx.span_of(init), ctx).strip()))
            else:
                emit(ctx, '    %s static %s %s = %s;' % (vis, t, name, tr_text(ctx.span_of(init), ctx).strip()))
        else:
            emit(ctx, '    %s static %s %s;' % (vis, t, name))


def _no_declarator_after_body(s):
    for i, t in enumerate(s):
        if t.t == '{':
            e = match(s, i)
            return all(x.t == ';' for x in s[e + 1:])
    return True


def struct_init(bt, init, ctx):
    """C brace initializer of a struct -> C# object initializer."""
    reg = ctx.reg
    sname = reg.struct_of(bt)
    inner = init[1:match(init, 0)]
    parts = [p for p in split_top(inner) if p]
    if not parts or (len(parts) == 1 and len(parts[0]) == 1 and parts[0][0].t == '0'):
        return 'default'
    if sname is None or sname not in reg.structs:
        ctx.todos += 1
        return 'default /* TODO(c2cs) init %s */' % text_sp(init)
    fields = reg.structs[sname]['fields']
    out = []
    for i, p in enumerate(parts):
        if p[0].t == '.' and len(p) > 2 and p[2].t == '=':
            fname = p[1].t
            val = p[3:]
            ftype = next((f[1] for f in fields if f[0] == fname), None)
            fdims = next((f[2] for f in fields if f[0] == fname), [])
        else:
            if i >= len(fields):
                break
            fname, ftype, fdims = fields[i][0], fields[i][1], fields[i][2]
            val = p
        if isinstance(ftype, dict):
            out.append('/* TODO(c2cs) nested */')
            ctx.todos += 1
            continue
        if val and val[0].t == '{':
            if fdims:
                out.append('/* TODO(c2cs) array field %s = %s */' % (fname, text_sp(val)))
                ctx.todos += 1
                continue
            out.append('%s = %s' % (ident_out(fname), struct_init(ftype, val, ctx)))
        else:
            out.append('%s = %s' % (ident_out(fname), text(tr_expr_tokens(val, ctx)).strip()))
    return 'new %s { %s }' % (sname, ', '.join(out))


def tr_table(bt, d, ctx, vis, storage):
    reg = ctx.reg
    name = ident_out(d['name'])
    dims = []
    for dm in d['dims']:
        if strip_ws(dm):
            dims.append(eval_const(text_sp(strip_ws(dm)), reg))
        else:
            dims.append(None)
    init = strip_ws(d['init']) if d['init'] else None
    stars = d['stars']
    elem = bt + '*' * stars
    if d.get('fn'):
        elem = fn_ptr_text(bt, d['stars'], d['fn']['params'], reg)
    base = reg.resolve_base(bt) if not stars else None
    sname = reg.struct_of(bt) if not stars else None
    if init is None:
        # zeroed mutable table
        total = 1
        for x in dims:
            total *= x or 1
        ptype = elem_type_of(elem, dims[1:]) if len(dims) > 1 else elem
        emit(ctx, '    %s static readonly %s* %s = Tab.Zeroed<%s>(%d);' % (
            vis, ptype, name, ptype, dims[0] or 0))
        return
    if dims and dims[0] is None:
        # infer first dim from initializer
        sub = 1
        for x in dims[1:]:
            sub *= x
        top = [p for p in split_top(init[1:match(init, 0)]) if p]
        if top and top[0][0].t == '{' or len(dims) == 1:
            dims[0] = len(top) if (top and top[0][0].t == '{') or len(dims) == 1 else (len(top) + sub - 1) // sub
        else:
            dims[0] = (len(top) + sub - 1) // sub
    td = reg.typedefs.get(bt)
    if not stars and td and re.match(r'^A\d+<', td):
        # a table of an array typedef (InterpKernel, vp9_coeff_probs_model)
        tdims, tbase = parse_inline(td)
        flat = flatten_init(init, dims + tdims, reg)
        vals = tr_scalar_list(flat, ctx)
        pb = reg.resolve_base(tbase)
        ptype = elem_type_of(bt, dims[1:]) if len(dims) > 1 else bt
        emit(ctx, '    %s static readonly %s* %s = Tab.Make<%s, %s>(\n%s);' % (
            vis, ptype, name, ptype, pb, fmt_list(vals)))
        return
    if bt in reg.fnptr and not stars and CODEC == 'AV1':
        # a table of a function pointer typedef: nint, cast at each use (patches_av1.fn_tables)
        vals = tr_scalar_list(flatten_init(init, dims, reg), ctx)
        ptype = elem_type_of('nint', dims[1:])
        emit(ctx, '    %s static readonly %s* %s = Tab.Make<%s, nint>(   // fn table of %s\n%s);' % (
            vis, ptype, name, ptype, bt, fmt_list(['0' if v in ('0', 'null') else '(nint)((%s)(&%s))' % (bt, v) for v in vals], 4)))
        return
    if stars or d.get('fn'):
        flat = flatten_init(init, dims, reg)
        vals = tr_scalar_list(flat, ctx)
        ptype = elem
        if len(dims) == 1:
            if d.get('fn'):
                emit(ctx, '    %s static readonly nint* %s = Tab.Ptrs(\n%s);  // %s' % (
                    vis, name, fmt_list(['(nint)&' + v for v in vals], 4), elem))
            else:
                vals = ['(nint)cstr(%s)' % v if v.startswith('"') else v for v in vals]
                emit(ctx, '    %s static readonly %s* %s = Tab.Ptrs<%s>(\n%s);' % (
                    vis, elem, name, elem[:-1], fmt_list(vals, 4)))
        else:
            ptype = elem_type_of(elem if not d.get('fn') else 'nint', dims[1:])
            emit(ctx, '    %s static readonly %s* %s = Tab.Make<%s, nint>(\n%s);' % (
                vis, ptype, name, ptype, fmt_list(['(nint)' + ('&' if d.get('fn') else '') + v for v in vals], 4)))
        return
    if sname and sname in reg.structs:
        # array of structs: flatten if all leaf fields share one primitive type
        leaves = struct_leaves(sname, reg)
        if leaves is None and len(dims) == 1 and dims[0]:
            emit_init_table(ctx, vis, sname, name, dims[0], type_desc_named(bt, dims, reg), init)
            return
        if leaves is None:
            emit(ctx, '    // TODO(c2cs) struct table %s %s' % (bt, d['name']))
            emit(ctx, '    %s static readonly %s* %s = null; /* %s */' % (vis, bt, name, text_sp(init)[:200]))
            ctx.todos += 1
            return
        ltype, nleaves, ptrs = leaves
        flat = flatten_typed(init, type_desc(bt, dims, reg))
        vals = tr_scalar_list(flat, ctx)
        ptype = elem_type_of(bt, dims[1:]) if len(dims) > 1 else bt
        if ltype.startswith('delegate*'):
            vals = ['(nint)(%s)%s' % (ltype, v if v.startswith('&') else '&' + v) if v not in ('0', 'null') else '0'
                    for v in vals]
            ltype = 'nint'
        elif ptrs:
            vals = ['(nint)' + v if v != '0' else '0' for v in vals]
            ltype = 'nint'
        emit(ctx, '    %s static readonly %s* %s = Tab.Make<%s, %s>(\n%s);' % (
            vis, ptype, name, ptype, ltype, fmt_list(vals, 8 if not ptrs else 3)))
        return
    flat = flatten_init(init, dims, reg)
    vals = tr_scalar_list(flat, ctx)
    if base not in PRIM_TAB:
        emit(ctx, '    // TODO(c2cs) table of %s' % bt)
        ctx.todos += 1
        base = 'int'
    if len(dims) == 1:
        emit(ctx, '    %s static readonly %s* %s = Tab.%s(\n%s);' % (
            vis, bt, name, PRIM_TAB[base], fmt_list(vals)))
    else:
        ptype = elem_type_of(bt, dims[1:])
        emit(ctx, '    %s static readonly %s* %s = Tab.Make<%s, %s>(\n%s);' % (
            vis, ptype, name, ptype, base, fmt_list(vals)))


def struct_leaves(sname, reg, depth=0):
    """(leaf type, count, has_ptrs) if all leaves have one size class, else None."""
    if depth > 5 or sname not in reg.structs:
        return None
    types = []
    count = 0
    ptrs = False
    for f in reg.structs[sname]['fields']:
        ft = f[1]
        if isinstance(ft, dict):
            return None
        n = 1
        for dm in f[2]:
            v = eval_const(dm, reg)
            if v is None:
                return None
            n *= v
        if ft.endswith('*') or ft.startswith('delegate*'):
            types.append('nint')
            ptrs = True
            count += n
            continue
        sub = reg.struct_of(ft)
        if sub:
            r = struct_leaves(sub, reg, depth + 1)
            if r is None:
                return None
            types.append(r[0])
            count += r[1] * n
            ptrs = ptrs or r[2]
            continue
        types.append(reg.resolve_base(ft))
        count += n
    if len(set(types)) != 1:
        return None
    return types[0], count, ptrs


def tr_typedef(s, ctx):
    reg = ctx.reg
    is_typedef = s[0].t == 'typedef'
    k = 1 if is_typedef else 0
    while k < len(s) and s[k].t in ('const', 'volatile'):
        k += 1
    if s[k].t in ('struct', 'union', 'enum'):
        kind = s[k].t
        tag = s[k + 1].t if s[k + 1].k == 'ident' else None
        b = k + 1 if s[k + 1].t == '{' else k + 2
        if b < len(s) and s[b].t == '{':
            e = match(s, b)
            body = s[b + 1:e]
            names = [t.t for t in s[e + 1:] if t.k == 'ident']
            if kind == 'enum':
                tr_enum(body, ctx, (names[0] if names else tag))
                return
            csname = names[0] if (is_typedef and names) else tag
            tr_struct(csname, body, kind == 'union', ctx)
            return
        return   # forward typedef: alias generated globally
    # plain typedef: aliases are generated globally (aliases command)
    return


def tr_enum(body, ctx, tname):
    reg = ctx.reg
    emit(ctx, '    // enum %s' % (tname or '(anonymous)'))
    for item in split_top(body):
        if not item:
            continue
        name = item[0].t
        c = reg.consts.get(name, {})
        v = c.get('val')
        expr = c.get('expr', '0')
        if len(item) > 2 and item[1].t == '=':
            emit(ctx, '    internal const int %s = %s;' % (name, tr_text(item[2:], ctx).strip()))
        else:
            emit(ctx, '    internal const int %s = %s;' % (name, v if v is not None else expr))


def tr_struct(csname, body, is_union, ctx, nested_indent='    '):
    reg = ctx.reg
    lines = []
    ind = nested_indent
    if is_union:
        lines.append(ind + '[StructLayout(LayoutKind.Explicit)]')
    lines.append(ind + 'internal unsafe struct %s' % csname)
    lines.append(ind + '{')
    fields = scan_fields(body, reg) if body else reg.structs.get(csname, {}).get('fields', [])
    nested_defs = []
    for f in fields:
        fname, ftype, fdims = f
        pre = '[FieldOffset(0)] ' if is_union else ''
        if isinstance(ftype, dict):
            sub = '%s_%s' % (csname, fname)
            nested_defs.append((sub, ftype))
            t = sub
            lines.append(ind + '    %spublic %s %s;' % (pre, t, ident_out(fname)))
            continue
        if fname == 'TODO':
            lines.append(ind + '    // TODO(c2cs) field: ' + str(ftype))
            ctx.todos += 1
            continue
        dims = [eval_const(x, reg) for x in fdims]
        base = ftype
        if base.startswith('delegate*'):
            if dims:
                total = 1
                for x in dims:
                    total *= x or 0
                t = elem_type_of('nint', dims)
                lines.append(ind + '    %spublic %s %s;  // %s' % (pre, t, ident_out(fname), base))
            else:
                lines.append(ind + '    %spublic %s %s;' % (pre, base, ident_out(fname)))
            continue
        if base in reg.fntype:
            base = reg.fntype[base] + base[len(base):]
        elif base.rstrip('*') in reg.fntype:
            bn = base.rstrip('*')
            base = reg.fntype[bn] + '*' * (len(base) - len(bn) - 1)
        if not dims:
            lines.append(ind + '    %spublic %s %s;' % (pre, base, ident_out(fname)))
            continue
        bres = reg.resolve_base(base) if not base.endswith('*') else base
        # C# fixed buffers take no nint/nuint (intptr_t, size_t): those go inline.
        if len(dims) == 1 and bres in PRIM and bres not in ('nint', 'nuint') and not base.endswith('*') and not is_union:
            lines.append(ind + '    public fixed %s %s[%s];' % (base, ident_out(fname), fdims[0]))
        else:
            t = elem_type_of(base, dims)
            lines.append(ind + '    %spublic %s %s;' % (pre, t, ident_out(fname)))
    lines.append(ind + '}')
    for sub, nd in nested_defs:
        lines.append('')
        reg.structs[sub] = {'fields': nd['nested'], 'union': nd['union']}
        sub_lines = []
        save = ctx.out
        ctx.out = sub_lines
        tr_struct(sub, [], nd['union'], ctx)
        ctx.out = save
        lines.extend(sub_lines)
    ctx.out.append('\n'.join(lines))


# ---- functions ----

LOOP_KW = {'for', 'while', 'do'}


def tr_function(toks, ctx, leading):
    reg = ctx.reg
    s_all = toks
    # header part: up to first '{' at depth 0 after ')'
    b = None
    for i, t in enumerate(s_all):
        if t.t == '{':
            b = i
            break
    head = strip_ws(s_all[:b])
    body = s_all[b:]
    bt, cbt, k, storage = parse_base_type(head, 0, reg)
    if bt is None:
        bt = 'int'
    stars = 0
    while k < len(head) and head[k].t == '*':
        stars += 1
        k += 1
    name = head[k].t
    e = match(head, k + 1)
    params = cs_param_list(head[k + 2:e], reg)
    is_static = 'static' in storage
    inline = any(t.t in ('INLINE', 'inline', '__forceinline') for t in head[:k])
    vis = 'private' if (is_static and not ctx.is_header) else 'internal'
    ctx.local_types = {}
    ctx.func_name = name
    for t, n in params:
        ctx.local_types[n] = (t, None)
    attr = '    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n' if inline else ''
    ptxt = ', '.join('%s %s' % (t, ident_out(n)) for t, n in params)
    sig_ = '%s    %s static %s %s(%s)' % (attr, vis, bt + '*' * stars, name, ptxt)
    body_txt = tr_body(body, ctx)
    if CODEC == 'AV1':   # two functions of a file can each have a static of the same name
        body_txt = apply_renames(body_txt, ctx)
        ctx.renames = {}
    ctx.out.append(sig_ + '\n    ' + body_txt)


def tr_body(body, ctx):
    """Translate a function body token list starting with '{'."""
    reg = ctx.reg
    out = []
    hoist = []       # (decl text) to insert after the opening brace
    n = len(body)
    i = 0
    # block stack: each entry True if inside a loop
    block_loop = []
    pending_loop = False
    stmt_start = True
    paren_depth = 0
    for_header = False
    for_paren_depth = 0
    while i < n:
        t = body[i]
        if t.k in ('ws', 'comment'):
            out.append(t)
            i += 1
            continue
        if t.k == 'pp':
            if re.match(r'\s*#\s*(define|undef)\b', t.t):
                i += 1   # macro already expanded where used
                continue
            out.append(Tok('comment', '// TODO(c2cs) pp: ' + t.t.replace('\n', ' ')))
            ctx.todos += 1
            i += 1
            continue
        if t.t == '{' and paren_depth == 0:
            # aggregate initializer braces are consumed with declarations, so this is a block
            in_loop = (block_loop[-1] if block_loop else False) or pending_loop
            block_loop.append(in_loop)
            pending_loop = False
            out.append(t)
            if len(block_loop) == 1:
                out.append(Tok('pp', '@@HOIST@@'))
            stmt_start = True
            i += 1
            continue
        if t.t == '}' and paren_depth == 0:
            block_loop.pop()
            out.append(t)
            stmt_start = True
            i += 1
            continue
        if t.t == ';' and paren_depth == 0:
            out.append(t)
            stmt_start = True
            i += 1
            continue
        if t.t == '(':
            paren_depth += 1
        elif t.t == ')':
            paren_depth -= 1
        if t.k == 'ident' and t.t in LOOP_KW:
            pending_loop = True
        if stmt_start and t.k == 'ident' and t.t in ('else', 'case', 'default', 'return', 'if',
                                                    'for', 'while', 'do', 'switch', 'goto',
                                                    'break', 'continue'):
            out.append(t)
            i += 1
            if t.t in ('for',):
                # the for header may contain a declaration: handle "for (int i = 0;"
                j = _next_sig(body, i - 1)
                if j is not None and body[j].t == '(':
                    out.extend(body[i:j + 1])
                    i = j + 1
                    paren_depth += 1
                    stmt_start = True
                    continue
            stmt_start = t.t in ('else', 'do')
            continue
        if stmt_start and t.k == 'ident' and t.t == 'enum':
            # a block's own enum { A, B = 4, C }; (vp8_find_near_mvs): local constants
            j = _next_sig(body, i)
            if j is not None and body[j].t == '{':
                e = match(body, j)
                parts, expr, off = [], '', 0
                for item in split_top([x for x in body[j + 1:e] if x.k not in ('ws', 'comment')]):
                    if not item:
                        continue
                    if len(item) > 2:
                        expr, off = text(tr_expr_tokens(item[2:], ctx)).strip(), 0
                    parts.append('%s = %s' % (item[0].t, '%s + %d' % (expr, off) if expr and off else expr or str(off)))
                    off += 1
                out.append(Tok('ident', 'const int ' + ', '.join(parts)))
                i = e + 1
                stmt_start = False
                continue
        if stmt_start:
            r = try_decl(body, i, ctx, block_loop and block_loop[-1], paren_depth > 0)
            if r is not None:
                txt, j, hoisted = r
                if hoisted:
                    hoist.extend(h for h in hoisted if h not in hoist)
                out.append(Tok('ident', txt))
                i = j
                stmt_start = True
                if paren_depth > 0:
                    # for-init declaration consumed through ';'
                    pass
                continue
            stmt_start = False
            # label "name:"
        # expression tokens up to the end of statement handled token by token
        seg_end = i + 1
        SPECIAL = ('sizeof', 'va_arg', 'struct', 'union', 'enum', 'unsigned', 'signed', 'short', 'long', 'char')
        out.extend(tr_expr_tokens([t], ctx) if t.k != 'ident' or t.t not in SPECIAL else [])
        if t.k == 'ident' and t.t in SPECIAL:
            # need lookahead: translate the run up to the matching close or type end
            j = i + 1
            if t.t in ('sizeof', 'va_arg'):
                k = _next_sig(body, i)
                if k is not None and body[k].t == '(':
                    j = match(body, k) + 1
                else:
                    j = (k or i) + 1
            elif t.t in ('struct', 'union', 'enum'):
                j = (_next_sig(body, i) or i) + 1
            else:
                while j < n and (body[j].k == 'ws' or body[j].t in TYPE_WORDS):
                    j += 1
            out.extend(tr_expr_tokens(body[i:j], ctx))
            i = j
            continue
        if t.t == '(':
            # (*fp)( and (void) handled by tr_expr_tokens on a window
            j = _next_sig(body, i)
            if j is not None and body[j].t in ('*', 'void'):
                k = match(body, i)
                window = body[i:k + 2] if k + 1 < n else body[i:k + 1]
                tw = tr_expr_tokens(window, ctx)
                if text(tw) != text(window):
                    out.pop()   # the '(' appended above
                    paren_depth -= 1
                    out.extend(tw)
                    i = i + len(window)
                    # recount parens in window
                    paren_depth += sum(1 for x in window if x.t == '(') - sum(1 for x in window if x.t == ')')
                    continue
        i += 1
    # insert hoisted declarations
    res = []
    for t in out:
        if t.k == 'pp' and t.t == '@@HOIST@@':
            for h in hoist:
                res.append(Tok('ws', '\n  '))
                res.append(Tok('ident', h))
            continue
        res.append(t)
    return text(res)


def try_decl(body, i, ctx, in_loop, in_for):
    """If body[i:] starts a declaration statement, translate it. Returns (text, next_i, hoisted)."""
    reg = ctx.reg
    # collect the statement's significant tokens up to ';' at depth 0
    j = i
    depth = 0
    while j < len(body):
        u = body[j]
        if u.t in ('(', '[', '{'):
            depth += 1
        elif u.t in (')', ']', '}'):
            depth -= 1
            if depth < 0:
                return None
        elif u.t == ';' and depth == 0:
            break
        j += 1
    if j >= len(body):
        return None
    st = strip_ws(body[i:j])
    if not st:
        return None
    # map significant tokens back to the body so initializers keep their spacing
    pos = {id(t): q for q, t in enumerate(body[i:j], i)}
    ctx.span_of = lambda ts: body[pos[id(ts[0])]:pos[id(ts[-1])] + 1] if ts and id(ts[0]) in pos and id(ts[-1]) in pos else ts
    first = st[0]
    is_aligned = first.t == 'DECLARE_ALIGNED'
    if is_aligned:
        # DECLARE_ALIGNED(n, T, decl) [= init]
        e = match(st, 1)
        args = split_top(st[2:e])
        if len(args) < 3:
            return None
        tdecl = args[1] + args[2] + st[e + 1:]
        st = tdecl
        first = st[0]
    if first.k != 'ident':
        return None
    if first.t in ('static',):
        pass
    elif not (first.t in TYPE_WORDS or first.t in ('const', 'struct', 'union', 'enum', 'volatile', 'register') or
              reg.is_type_name(first.t)):
        return None
    bt, cbt, k, storage = parse_base_type(st, 0, reg)
    if bt is None:
        return None
    if k >= len(st):
        return None
    if not (st[k].k == 'ident' or st[k].t in ('*', '(')):
        return None
    if st[k].k == 'ident' and k + 1 < len(st) and st[k + 1].t == '(' and not reg.is_type_name(st[0].t):
        return None
    ds = parse_declarators(st, k, len(st), reg)
    parts = []
    hoisted = []
    for d in ds:
        if not d['name']:
            return None
        name = ident_out(d['name'])
        if 'static' in storage:
            # static local -> class-level field
            fname = '%s_%s' % (ctx.func_name, d['name'])
            dd = dict(d)
            save = ctx.out
            ctx.out = ctx.statics_hoisted
            if d['dims'] or (d['init'] and strip_ws(d['init'])[0].t == '{'):
                tr_table(bt, dict(d, name=fname), ctx, 'private', storage)
            else:
                t = type_text(bt, d, reg)
                init = (' = ' + tr_text(d['init'], ctx).strip()) if d['init'] else ''
                kw = 'const' if 'const' in storage and d['stars'] == 0 and d['init'] else 'static'
                ctx.out.append('    private %s %s %s%s;' % (kw, t, fname, init))
            ctx.out = save
            if d['dims']:
                sdims = [eval_const(text_sp(strip_ws(dm)), reg) if strip_ws(dm) else None for dm in d['dims']]
                sinit = strip_ws(d['init']) if d['init'] else None
                if sdims[0] is None and sinit:
                    sdims[0] = len([q for q in split_top(sinit[1:match(sinit, 0)]) if q])
                ctx.local_types[d['name']] = (type_text(bt, dict(d, dims=[]), reg), sdims)
            # make the body refer to the hoisted name
            ctx.renames = getattr(ctx, 'renames', {})
            ctx.renames[d['name']] = fname
            parts.append('/* static %s hoisted to %s */' % (d['name'], fname))
            continue
        if d['dims']:
            dims = [eval_const(text_sp(strip_ws(dm)), reg) if strip_ws(dm) else None for dm in d['dims']]
            elem = type_text(bt, dict(d, dims=[]), reg)
            init = strip_ws(d['init']) if d['init'] else None
            if dims[0] is None and init:
                top = [p for p in split_top(init[1:match(init, 0)]) if p]
                dims[0] = len(top)
            total = 1
            for x in dims:
                total *= x if x else 1
            dimtxt = [tr_text(dm, ctx).strip() for dm in d['dims']]
            if len(dims) == 1:
                ptype = elem
                alloc = 'stackalloc %s[%s]' % (elem, dimtxt[0] if dimtxt[0] and (dims[0] is None or not dimtxt[0].isdigit()) else dims[0])
            else:
                if any(x is None for x in dims[1:]):
                    return None
                ptype = elem_type_of(elem, dims[1:])
                alloc = 'stackalloc %s[%s]' % (ptype, dimtxt[0] or dims[0])
            ctx.local_types[d['name']] = (elem, dims)
            zero_init = init is not None and (len(init) == 3 and init[1].t == '0' or all(
                q.t in ('{', '}', ',', '0', 'NULL') or q.k in ('ws', 'comment') for q in init))
            esname = reg.struct_of(bt) if d['stars'] == 0 else None
            if init and not zero_init and esname and esname in reg.structs:
                # MV mvs[] = { { -len, 0 }, ... }: C brace elision, field by field
                assigns = ['%s%s = %s;' % (name, path, tr_scalar_list([val], ctx)[0])
                           for path, _, val in flatten_paths(init, type_desc_named(bt, dims, reg))]
                if in_loop:
                    hoisted.append('%s* %s = %s;' % (ptype, name, alloc))
                    parts.append(' '.join(['memset(%s, 0, %d * sizeof(%s));' % (name, dims[0], ptype)] + assigns))
                else:
                    parts.append(' '.join(['%s* %s = %s;' % (ptype, name, alloc)] + assigns))
                continue
            if init and not zero_init:
                flat = flatten_init(init, dims, reg)
                vals = tr_scalar_list(flat, ctx)
                if len(dims) == 1:
                    decl = '%s* %s = stackalloc %s[%d] { %s };' % (ptype, name, elem, len(vals), ', '.join(vals))
                else:
                    decl = '%s* %s__flat = stackalloc %s[%d] { %s }; %s* %s = (%s*)%s__flat;' % (
                        elem, name, elem, len(vals), ', '.join(vals), ptype, name, ptype, name)
                if in_loop:
                    hoisted.append('%s* %s = %s;' % (ptype, name, alloc))
                    if len(dims) == 1:
                        parts.append(' '.join('%s[%d] = %s;' % (name, q, v) for q, v in enumerate(vals)))
                    else:
                        parts.append(' '.join('((%s*)%s)[%d] = %s;' % (elem, name, q, v) for q, v in enumerate(vals)))
                else:
                    parts.append(decl)
            else:
                if in_loop:
                    hoisted.append('%s* %s = %s;' % (ptype, name, alloc))
                    if zero_init:
                        parts.append('memset(%s, 0, %d * sizeof(%s));' % (name, total, elem))
                elif zero_init:
                    # The library skips .NET's zeroing of locals ([module: SkipLocalsInit], as
                    # C leaves them), so "= { 0 }" zeroes explicitly.
                    parts.append('%s* %s = %s; memset(%s, 0, %d * sizeof(%s));' % (ptype, name, alloc, name, total, elem))
                else:
                    parts.append('%s* %s = %s;' % (ptype, name, alloc))
            continue
        t = type_text(bt, d, reg)
        ctx.local_types[d['name']] = (t, None)
        if d['init']:
            init = strip_ws(d['init'])
            if init and init[0].t == '{':
                parts.append('%s %s = %s;' % (t, name, struct_init(bt, init, ctx)))
            else:
                parts.append('%s %s = %s;' % (t, name, tr_text(ctx.span_of(init), ctx).strip()))
        else:
            parts.append('%s %s;' % (t, name))
    txt = ' '.join(parts)
    if in_for:
        # for (int i = 0; ...: keep a single declaration, ';' consumed by caller text
        txt = txt
    return txt, j + 1, hoisted


def apply_renames(code, ctx):
    rn = getattr(ctx, 'renames', {})
    for a, b in rn.items():
        code = re.sub(r'(?<![\w.>])%s\b' % re.escape(a), b, code)
    return code


def inline_scoped_macros(toks, reg):
    """Macros a file #undefs are scoped: #define FEATURES 8 ... #undef FEATURES
    ... #define FEATURES 7, or CHECK_BETTER(v, r, c) and later a different
    object-like CHECK_BETTER. The registry keeps one definition per name and
    C# consts are class-wide, so these expand here, in file order, with the
    definition in force at each use (plain C preprocessing)."""
    undefd = set()
    for t in toks:
        if t.k == 'pp':
            m = re.match(r'\s*#\s*undef\s+([A-Za-z_]\w*)', t.t)
            if m and m.group(1) not in KEEP_MACROS:
                undefd.add(m.group(1))
    if not undefd:
        return toks

    class _NoReg:
        macros = {}

    cur = {}      # the scoped macros in force
    local = {}    # this file's other (non-const) macros, which may call scoped ones
    out = []
    chunk = []

    def flush():
        if chunk:
            if cur:
                defs = dict(local)
                defs.update(cur)
                res, _ = expand_macros(chunk, _NoReg, defs, False)
                out.extend(res)
            else:
                out.extend(chunk)
            del chunk[:]

    for t in toks:
        if t.k == 'pp':
            p = re.sub(r'\\\r?\n', ' ', t.t.strip())
            m = re.match(r'#\s*define\s+([A-Za-z_]\w*)(\(([^)]*)\))?(.*)$', p, re.S)
            if m and (m.group(1) in undefd or (m.group(1) in reg.macros and m.group(1) not in KEEP_MACROS)):
                flush()
                params = None
                if m.group(2):
                    params = [x.strip() for x in m.group(3).split(',')]
                    if params == ['']:
                        params = []
                body = re.sub(r'/\*.*?\*/|//[^\n]*', ' ', m.group(4)).strip()
                if m.group(1) in undefd:
                    cur[m.group(1)] = {'params': params, 'body': body}
                    out.append(Tok('ws', '\n'))
                    continue
                local[m.group(1)] = {'params': params, 'body': body}
                chunk.append(t)
                continue
            m = re.match(r'#\s*undef\s+([A-Za-z_]\w*)', p)
            if m and m.group(1) in undefd:
                flush()
                cur.pop(m.group(1), None)
                out.append(Tok('ws', '\n'))
                continue
        chunk.append(t)
    flush()
    return out


def translate_files(reg, files, cls, out_path):
    ctx_parts = []
    header_lines = []
    all_used = set()
    body = []
    for f in files:
        src = open(f, encoding='utf-8', errors='replace').read()
        is_header = f.endswith('.h')
        toks = inline_scoped_macros(lex(src), reg)
        # local macros (function-like or non-const object-like)
        local_macros = {}
        for t in toks:
            if t.k == 'pp':
                m = re.match(r'\s*#\s*define\s+([A-Za-z_]\w*)', t.t)
                if m and m.group(1) in reg.macros:
                    local_macros[m.group(1)] = reg.macros[m.group(1)]
        toks, used = expand_macros(toks, reg, local_macros, expand_all_header=True)
        all_used |= used
        ctx = Ctx(reg, cls, is_header)
        items = items_of(toks)
        pending_comments = []
        for kind, it in items:
            if kind == 'ws':
                if it[0].t.count('\n') >= 2:
                    ctx.out.append('')
                continue
            if kind == 'comment':
                c = it[0].t
                if 'Copyright' in c and ('WebM project' in c or 'Alliance for Open Media' in c):
                    continue
                ctx.out.append('    ' + c.replace('\n', '\n    ') if c.startswith('/*') else '    ' + c)
                continue
            if kind == 'pp':
                p = it[0].t.strip().replace('\\\n', ' ')
                m = re.match(r'#\s*define\s+([A-Za-z_]\w*)\s+(.*)$', p, re.S)
                if m and m.group(1) in reg.consts and reg.consts[m.group(1)].get('macro'):
                    name = m.group(1)
                    expr = re.sub(r'/\*.*?\*/|//.*', '', m.group(2)).strip()
                    ctx.out.append('    %s const %s %s = %s;' % (
                        'internal' if is_header else 'private',
                        const_type(expr, reg), name, text(tr_expr_tokens(lex(expr), ctx)).strip()))
                continue
            if kind == 'func':
                tr_function(it, ctx, None)
                continue
            tr_toplevel_decl(it, ctx, None)
        code = '\n'.join(ctx.out)
        code = apply_renames(code, ctx)
        if ctx.statics_hoisted:
            code = '\n'.join(ctx.statics_hoisted) + '\n\n' + code
        body.append('    // ---- %s ----\n' % os.path.basename(f) + code)
        print('%s: %d TODOs' % (f, ctx.todos), file=sys.stderr)
    code = '\n\n'.join(body)
    code = re.sub(r'\n{3,}', '\n\n', code)
    res = file_header(out_path, files) + 'namespace %s;\n\ninternal static unsafe partial class %s\n{\n%s\n}\n' % (NS, cls, code)
    res = hoist_structs(res)
    open(out_path, 'w', encoding='utf-8', newline='\n').write(res)
    if all_used:
        print('expanded macros: ' + ' '.join(sorted(all_used)), file=sys.stderr)
    if NEEDED_A or NEEDED_P:
        print('inline arrays: A' + ','.join(map(str, sorted(NEEDED_A))) + ' P' + ','.join(map(str, sorted(NEEDED_P))), file=sys.stderr)


AUTHOR = ('5.5', '5-5') if CODEC == 'VP9' else ('5.6', '5-6')
CREATED = '28 Nov 2026' if CODEC == 'VP9' else '28 Dec 2026'


def file_header(out_path, files):
    rels = []
    year = '2010'
    for f in files:
        r = f.replace(chr(92), '/')
        # the path within libvpx (vp9/common/x.h, vpx_dsp/x.c), wherever the pruned tree is
        m = re.search(r'(?:^|/)((?:vp[89]|vpx\w*|av1|aom\w*)/(?:[^/]+/){0,2}[^/]+)$', r)
        rels.append(m.group(1) if m else r)
    src = open(files[0], encoding='utf-8', errors='replace').read()
    for f in files:
        m = re.search(r'Copyright \(c\) (\d{4})(?: The WebM|, Alliance)', open(f, encoding='utf-8', errors='replace').read())
        if m:
            year = m.group(1)
            break
    h = ['//-----------------------------------------------------------------------------',
         '// Filename: %s' % os.path.basename(out_path),
         '//',
         '// Description: Port of:']
    h += ['//  - %s' % r for r in rels]
    h += ['// libvpx commit d1186e5b1.',
          '//',
          '// Author(s):',
          '// Claude Opus %s (Anthropic AI assistant, model: claude-opus-%s), commissioned by Aaron Clauson' % AUTHOR,
          '//',
          '// History:',
          '// %s  Claude          Created.' % CREATED,
          '//',
          '// License:',
          '// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.',
          '// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS',
          '// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.',
          '//-----------------------------------------------------------------------------',
          '',
          '/*',
          ' *  Copyright (c) %s The WebM project authors. All Rights Reserved.' % year,
          ' *',
          ' *  Use of this source code is governed by a BSD-style license',
          ' *  that can be found in the LICENSE file in the root of the source',
          ' *  tree. An additional intellectual property rights grant can be found',
          ' *  in the file PATENTS.  All contributing project authors may',
          ' *  be found in the AUTHORS file in the root of the source tree.',
          ' */',
          '', '']
    if CODEC == 'AV1':
        i = h.index('// libvpx commit d1186e5b1.')
        h[i] = '// libaom commit d03d2c63a.'
        i = next(j for j, l in enumerate(h) if l.startswith('// The ported code'))
        h[i:i + 2] = ['// The ported code is covered by the libaom LICENSE (BSD 2-Clause) and PATENTS',
                      '// files, reproduced in LIBAOM_LICENSE and LIBAOM_PATENTS.']
        i = h.index('/*')
        h[i:] = ['/*',
                 ' * Copyright (c) %s, Alliance for Open Media. All rights reserved.' % year,
                 ' *',
                 ' * This source code is subject to the terms of the BSD 2 Clause License and',
                 ' * the Alliance for Open Media Patent License 1.0. If the BSD 2 Clause License',
                 ' * was not distributed with this source code in the LICENSE file, you can',
                 ' * obtain it at www.aomedia.org/license/software. If the Alliance for Open',
                 ' * Media Patent License 1.0 was not distributed with this source code in the',
                 ' * PATENTS file, you can obtain it at www.aomedia.org/license/patent.',
                 ' */', '',
                 '#nullable disable',
                 '', '']
    return chr(10).join(h)


def const_type(expr, reg):
    e = expr
    if re.search(r'\d\.\d*|\d[eE][+-]?\d', e) and not re.search(r'0[xX]', e):
        return 'float' if re.search(r'\d[fF]\b', e) else 'double'
    if re.search(r'\b\d+(ULL|ull|LLU|llu)\b', e):
        return 'ulong'
    if re.search(r'\b\d+(LL|ll)\b', e) or re.search(r'\(int64_t\)', e):
        return 'long'
    if re.search(r'\(uint64_t\)', e):
        return 'ulong'
    v = eval_const(e, reg)
    if isinstance(v, float):
        return 'double'
    if re.search(r'\b(0[xX][0-9a-fA-F]+|\d+)([uU][lL]?|[lL][uU])\b', e) or (isinstance(v, int) and v > 0x7fffffff and v <= 0xffffffff):
        return 'uint'
    if isinstance(v, int) and (v > 0xffffffff or v < -0x80000000):
        return 'long'
    return 'int'


def do_aliases(reg, out):
    lines = ['// Generated by refharness/tools/c2cs.py aliases: the C typedef names, as',
             '// global aliases of their C storage type.', '']
    if CODEC == 'AV1':
        lines[0] = '// Generated by the VP9 port\'s refharness/tools/c2cs.py aliases: the C typedef names, as'
    seen = set()
    for name in sorted(reg.typedefs):
        if name in ALIAS_BASE or name in reg.structs:
            continue
        t = reg.typedefs[name]
        if t == 'TODO_ARRAY_TYPEDEF':
            continue
        base = reg.resolve_base(name)
        if base == name or not base:
            continue
        base = resolve_inner(base, reg)
        uns = 'unsafe ' if '*' in base else ''
        lines.append('global using %s%s = %s;' % (uns, name, cs_qualify(base)))
        seen.add(name)
    for name in sorted(reg.fnptr):
        lines.append('global using unsafe %s = %s;' % (name, resolve_inner(reg.fnptr[name], reg)))
    for name in sorted(reg.fntype):
        lines.append('global using unsafe %s = %s;' % (name, resolve_inner(reg.fntype[name], reg)))
    open(out, 'w', encoding='utf-8', newline='\n').write('\n'.join(lines) + '\n')


NET = {'sbyte': 'System.SByte', 'byte': 'System.Byte', 'short': 'System.Int16',
       'ushort': 'System.UInt16', 'int': 'System.Int32', 'uint': 'System.UInt32',
       'long': 'System.Int64', 'ulong': 'System.UInt64', 'float': 'System.Single',
       'double': 'System.Double', 'bool': 'System.Boolean', 'nint': 'System.IntPtr',
       'nuint': 'System.UIntPtr', 'void': 'void'}


def resolve_inner(t, reg, depth=0):
    """Resolve typedef names inside a type text (alias targets cannot use aliases)."""
    def rep(m):
        n = m.group(0)
        if re.fullmatch(r'[AP]\d+', n):
            return NS + '.' + n
        if n in PRIM or n in ('void', 'delegate', 'System', 'SIPSorcery', CODEC):
            return n
        if n in reg.structs:
            return NS + '.' + n
        r = reg.resolve_base(n)
        if r == n:
            return n
        return resolve_inner(r, reg, depth + 1) if depth < 10 else r
    return re.sub(r'(?<![\w.])[A-Za-z_]\w*', rep, t)


def cs_qualify(t):
    # keyword types are allowed in alias targets in C# 12; qualify struct names only
    return t


def hoist_structs(src):
    """Move struct definitions out of the class to namespace level (with the
    comment lines directly above them), so they are plain namespace types."""
    lines = src.split('\n')
    keep = []
    moved = []
    i = 0
    n = len(lines)
    while i < n:
        l = lines[i]
        if l.startswith('    internal unsafe struct ') or l.startswith('    [StructLayout('):
            j = i
            while j < n and lines[j] != '    }':
                j += 1
            c = len(keep)
            while c > 0 and keep[c - 1].startswith('    //'):
                c -= 1
            block = keep[c:] + lines[i:j + 1]
            del keep[c:]
            moved.append('\n'.join(x[4:] if x.startswith('    ') else x for x in block))
            i = j + 1
            continue
        keep.append(l)
        i += 1
    if not moved:
        return src
    text = '\n'.join(keep).rstrip() + '\n'
    return text + '\n' + '\n\n'.join(moved) + '\n'


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return
    cmd = sys.argv[1]
    if cmd == 'scan':
        do_scan(sys.argv[2], sys.argv[3])
    elif cmd == 'tr':
        reg = Registry(json.load(open(sys.argv[2])))
        translate_files(reg, sys.argv[5:], sys.argv[4], sys.argv[3])
    elif cmd == 'hoist':
        for f in sys.argv[2:]:
            src = open(f, encoding='utf-8').read()
            open(f, 'w', encoding='utf-8', newline='\n').write(hoist_structs(src))
    elif cmd == 'aliases':
        reg = Registry(json.load(open(sys.argv[2])))
        do_aliases(reg, sys.argv[3])


if __name__ == '__main__':
    main()
