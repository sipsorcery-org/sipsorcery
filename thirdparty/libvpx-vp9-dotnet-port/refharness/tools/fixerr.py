#!/usr/bin/env python3
"""fixerr.py - patch the mechanical C -> C# conversion errors the compiler reports.

After c2cs.py, what remains are places where C converts silently and C# does
not: int/pointer truthiness, implicit narrowing on assignment, bool used as an
int, method groups used as function pointers, unassigned locals C leaves
uninitialised. Each fix reproduces the C semantics exactly:

  CS0266/CS1503 narrowing      -> (T)(expr)                (C truncation)
  CS0029/CS1503 int -> bool    -> (expr) != 0 / != null    (C truthiness)
  CS0029/CS1503 bool -> int    -> ((expr) ? 1 : 0)
  CS0023 !int                  -> (expr) == 0
  CS0019 int && int, int + bool, nuint + int ...
  CS0034 ambiguous mixes       -> cast the int side to the unsigned type (C rule)
  CS0428/CS1503 method group   -> &name
  CS0165 unassigned local      -> = default at its declaration (a scalar or pointer),
                                  Unsafe.SkipInit (a struct, as C leaves it)
  CS0031/CS0221 constant range -> unchecked((T)(expr))
  CS0030 (T)bool               -> (T)((expr) ? 1 : 0)

and, from the netstandard2.1 build, whose inline arrays are structs with an indexer:

  CS0212 &a[i] (an inline array element, or a member of one) -> addr(ref a[i])
  CS1666 a[i].buf (a fixed size buffer in an element)        -> addr(ref a[i])->buf

Usage: fixerr.py <csproj> [max_iterations] [file filter substring]
Builds net8.0 with end locations, applies the fixes, repeats; then the same for
netstandard2.1's CS0212 and CS1666, if the project targets it.
"""
import collections
import os
import re
import subprocess
import sys

ERR_RE = re.compile(r'^(?P<file>[A-Za-z]:[^(]+?)\((?P<l1>\d+),(?P<c1>\d+),(?P<l2>\d+),(?P<c2>\d+)\): error (?P<code>CS\d+): (?P<msg>.*?)(?: \[[^\]]*\])?$')

NUMERIC = {'sbyte', 'byte', 'short', 'ushort', 'int', 'uint', 'long', 'ulong', 'nint', 'nuint',
           'float', 'double', 'char'}
UNSIGNED = {'byte', 'ushort', 'uint', 'ulong', 'nuint'}


TFM = os.environ.get('PORT_TFM', 'net8.0')


def build(csproj, tfm=TFM):
    p = subprocess.run(['dotnet', 'build', csproj, '-f', tfm, '-p:ErrorEndLocation=true',
                        '-nologo', '-v:q', '-clp:NoSummary;ErrorsOnly'],
                       capture_output=True, text=True, encoding='utf-8', errors='replace')
    errs = []
    seen = set()
    for line in p.stdout.splitlines():
        m = ERR_RE.match(line.strip())
        if not m:
            continue
        key = (m['file'], m['l1'], m['c1'], m['l2'], m['c2'], m['code'], m['msg'])
        if key in seen:
            continue
        seen.add(key)
        errs.append(dict(file=m['file'], l1=int(m['l1']), c1=int(m['c1']), l2=int(m['l2']),
                         c2=int(m['c2']), code=m['code'], msg=m['msg']))
    return errs, p.stdout


def short_type(t):
    t = re.sub(r'\bSIPSorcery\.(?:VP[89]|AV1)\.', '', t)
    return t


def is_ptr(t):
    return t.endswith('*') or t.startswith('delegate*')


def is_num(t):
    return t in NUMERIC


def wrap(expr):
    e = expr.strip()
    if re.fullmatch(r'[\w.]+(\[[^\[\]]*\])*', e) or re.fullmatch(r'\([^()]*\)', e):
        return e
    if balanced_parens(e):
        return e
    return '(' + e + ')'


def paren_ok(e):
    d = 0
    for ch in e:
        if ch in '([':
            d += 1
        elif ch in ')]':
            d -= 1
            if d < 0:
                return False
    return d == 0


def balanced_parens(e):
    """True if e is '( ... )' with the outer parens matching each other."""
    if not (e.startswith('(') and e.endswith(')')):
        return False
    d = 0
    for i, ch in enumerate(e):
        if ch == '(':
            d += 1
        elif ch == ')':
            d -= 1
            if d == 0 and i != len(e) - 1:
                return False
    return True


def to_bool(expr, t):
    # Always parenthesised: the result replaces an operand in place, and
    # == / != bind looser than C's ! did (C: 1 >> !!x).
    if is_ptr(t):
        return '(%s != null)' % wrap(expr)
    return '(%s != 0)' % wrap(expr)


def from_bool(expr, target):
    s = '(%s ? 1 : 0)' % wrap(expr)
    if target and target not in ('int', 'long', 'double', 'float'):
        s = '(%s)%s' % (target, s)
    return s


COMPOUND_RE = re.compile(r'^(?P<lhs>[^=]*?[^=!<>+\-*/%&|^])\s*(?P<op><<=|>>=|[+\-*/%&|^]=)(?P<rhs>.*)$', re.S)


def cast(expr, target):
    # C's  a op= b  narrows the result to a's type; C# wants b to convert
    # implicitly to a's type, so cast b (the low bits of + - * & | ^ only
    # depend on the low bits of the operands; / % >> need the full form).
    m = COMPOUND_RE.match(expr.strip())
    if m and paren_ok(m.group('lhs')) and paren_ok(m.group('rhs')):
        lhs, op, rhs = m.group('lhs').strip(), m.group('op'), m.group('rhs').strip()
        if op in ('/=', '%=', '>>='):
            return '%s = (%s)(%s %s %s)' % (lhs, target, lhs, op[:-1], wrap(rhs))
        return '%s %s unchecked((%s)%s)' % (lhs, op, target, wrap(rhs))
    return '(%s)%s' % (target, wrap(expr))


def find_top_op(s, op):
    """Index of the last top-level binary occurrence of op in s, or -1."""
    d = 0
    best = -1
    i = 0
    n = len(s)
    in_str = None
    while i < n:
        ch = s[i]
        if in_str:
            if ch == '\\':
                i += 2
                continue
            if ch == in_str:
                in_str = None
            i += 1
            continue
        if ch in '"\'':
            in_str = ch
            i += 1
            continue
        if ch in '([{':
            d += 1
        elif ch in ')]}':
            d -= 1
        elif d == 0 and s.startswith(op, i):
            # not part of a longer operator
            before = s[i - 1] if i > 0 else ''
            after = s[i + len(op)] if i + len(op) < n else ''
            longer = False
            if op in ('<', '>') and (after in '<>=' or before in '<>'):
                longer = True
            if op in ('&', '|') and (after == op or before == op or after == '='):
                longer = True
            if op in ('+', '-') and (after in (op, '=') or before == op or after == '>'):
                longer = True
            if op in ('*', '/', '%', '^') and after == '=':
                longer = True
            if op in ('==', '!=') and False:
                longer = True
            if op in ('<<', '>>') and after == '=':
                longer = True
            if op == '=' and (after == '=' or before in '=!<>+-*/%&|^'):
                longer = True
            if not longer:
                # unary +/-/* /& : preceded (ignoring spaces) by an operator or start
                if op in ('-', '+', '*', '&'):
                    j = i - 1
                    while j >= 0 and s[j] == ' ':
                        j -= 1
                    if j < 0 or s[j] in '(,=+-*/%&|^!~<>?:':
                        i += len(op)
                        continue
                best = i
            i += len(op)
            continue
        i += 1
    return best


def fix_binary(text, op, lt, rt, code):
    i = find_top_op(text, op)
    if i < 0:
        return None
    L = text[:i]
    R = text[i + len(op):]
    lt, rt = short_type(lt), short_type(rt)
    lead = len(L) - len(L.lstrip())
    trail_r = len(R) - len(R.rstrip())
    Ls = L.strip()
    Rs = R.strip()
    sp_l = L[len(L.rstrip()):]
    sp_r = R[:len(R) - len(R.lstrip())]

    def join(a, b):
        return L[:lead] + a + sp_l + op + sp_r + b + (R[len(R.rstrip()):] if trail_r else '')
    if op in ('+=', '-=', '*=', '&=', '|=', '^=') and is_num(lt) and is_num(rt):
        # C: a op= b is a = (type of a)(a op b); the low bits only need b's
        return join(Ls, 'unchecked((%s)%s)' % (lt, wrap(Rs)))
    if op in ('<<', '>>') and rt not in ('int', 'bool') and is_num(rt) and is_num(lt):
        # C# shift counts are int
        return join(Ls, cast(Rs, 'int'))
    am = re.match(r'^[A](\d+)<(.+)>$', lt)
    if am and op in ('+', '-') and (is_num(rt) or is_ptr(rt)):
        # an array operand decays to a pointer to its first element
        return join('((%s*)&%s)' % (am.group(2), wrap(Ls)), Rs)
    am = re.match(r'^[A](\d+)<(.+)>$', rt)
    if am and op == '-' and is_ptr(lt):
        return join(Ls, '((%s*)&%s)' % (am.group(2), wrap(Rs)))
    if lt == 'string' or rt == 'string':
        # assert(0 && "message")
        return None
    if op in ('&&', '||'):
        a = Ls if lt == 'bool' else to_bool(Ls, lt)
        b = Rs if rt == 'bool' else to_bool(Rs, rt)
        return join(a, b)
    if lt == 'bool' and rt != 'bool':
        if op in ('==', '!=') and is_num(rt):
            return join(from_bool(Ls, None), Rs)
        if op in ('&', '|', '^') and is_num(rt):
            return join(from_bool(Ls, None), Rs)
        return join(from_bool(Ls, None), Rs)
    if rt == 'bool' and lt != 'bool':
        return join(Ls, from_bool(Rs, None))
    if lt == 'bool' and rt == 'bool' and op in ('+', '-', '*', '<', '>', '<=', '>='):
        return join(from_bool(Ls, None), from_bool(Rs, None))
    if is_ptr(lt) and is_num(rt) and Rs == '0':
        return join(Ls, 'null')
    if is_ptr(rt) and is_num(lt) and Ls == '0':
        return join('null', Rs)
    # unsigned/signed mixes C resolves by converting to the unsigned type
    if lt in ('nuint', 'ulong') and is_num(rt) and rt not in UNSIGNED:
        return join(Ls, cast(Rs, lt))
    if rt in ('nuint', 'ulong') and is_num(lt) and lt not in UNSIGNED:
        return join(cast(Ls, rt), Rs)
    if lt == 'nuint' and rt in UNSIGNED:
        return join(Ls, cast(Rs, 'nuint'))
    if rt == 'nuint' and lt in UNSIGNED:
        return join(cast(Ls, 'nuint'), Rs)
    if lt == 'nint' and is_num(rt):
        return join(Ls, cast(Rs, 'nint'))
    if rt == 'nint' and is_num(lt):
        return join(cast(Ls, 'nint'), Rs)
    return None


def strip_parens(e):
    e = e.strip()
    while balanced_parens(e):
        e = e[1:-1].strip()
    return e


def address_of(text):
    """CS0212, from the netstandard2.1 build: &E where E is an element of an inline array, or a
    member of one. There the arrays are structs with an indexer (netstandard/inline_arrays.cs),
    whose result C# won't take the address of. crt.addr(ref E) is the same pointer on every build."""
    e = text.strip()
    if not e.startswith('&') or e.startswith('&&'):
        return None
    return 'addr(ref %s)' % strip_parens(e[1:])


def fixed_buffer_member(text):
    """CS1666, from the netstandard2.1 build: E.buf, buf a fixed size buffer in an inline array
    element E, which C# won't read through the indexer's result: addr(ref E)->buf."""
    e = text.strip()
    d = 0
    for i in range(len(e) - 1, -1, -1):
        ch = e[i]
        if ch in ')]':
            d += 1
        elif ch in '([':
            d -= 1
        elif ch == '.' and d == 0:
            return 'addr(ref %s)->%s' % (strip_parens(e[:i]), e[i + 1:])
    return None


def fix_one(e, text):
    code, msg = e['code'], e['msg']
    if code == 'CS0212':
        return address_of(text)
    if code == 'CS1666':
        return fixed_buffer_member(text)
    m = re.match(r"Cannot implicitly convert type '(.+?)' to '(.+?)'", msg)
    if code in ('CS0266', 'CS0029') and m:
        x, y = short_type(m.group(1)), short_type(m.group(2))
        if y == 'bool' and (is_num(x) or is_ptr(x)):
            return to_bool(text, x)
        if x == 'bool' and is_num(y):
            return from_bool(text, y)
        if x == 'method group' or x.startswith('method'):
            return '&' + text.strip()
        if x == 'string' and y in ('byte*', 'sbyte*'):
            return 'cstr(%s)' % text.strip()
        if is_ptr(x) and x[:-1] == y:
            # a struct-valued table is a pointer to its native copy
            return '*' + wrap(text)
        if re.match(r'^[AP]\d+<', x) and is_ptr(y):
            return '(%s)&%s' % (y, wrap(text))
        if is_num(x) and is_ptr(y) and text.strip() == '0':
            return 'null'
        if code == 'CS0266':
            return cast(text, y)
        if is_ptr(x) and is_ptr(y):
            return cast(text, y)
        return None
    m = re.match(r"Argument \d+: cannot convert from '(.+?)' to '(.+?)'", msg)
    if code == 'CS1503' and m:
        x, y = short_type(m.group(1)), short_type(m.group(2))
        if x == 'method group':
            return '&' + text.strip()
        if x == 'string' and y in ('byte*', 'sbyte*'):
            return 'cstr(%s)' % text.strip()
        if y == 'bool' and (is_num(x) or is_ptr(x)):
            return to_bool(text, x)
        if x == 'bool' and is_num(y):
            return from_bool(text, y)
        if re.match(r'^[AP]\d+<', x) and is_ptr(y):
            return '(%s)&%s' % (y, wrap(text))
        if is_num(x) and is_num(y):
            return cast(text, y)
        if is_num(x) and is_ptr(y) and text.strip() == '0':
            return 'null'
        if is_ptr(x) and is_ptr(y):
            return cast(text, y)
        if is_ptr(x) and y == 'nint':
            return cast(text, 'nint')
        if x in ('byte*', 'sbyte*') and y == 'object':
            return 'Tab.ToStr(%s)' % text.strip()
        if x.startswith('ref ') or y.startswith('ref '):
            return None
        return None
    m = re.match(r"Operator '!' cannot be applied to operand of type '(.+?)'", msg)
    if code == 'CS0023' and m:
        t = short_type(m.group(1))
        s = text.strip()
        if not s.startswith('!'):
            return None
        inner = s[1:].strip()
        if is_ptr(t):
            return '(%s == null)' % wrap(inner)
        return '(%s == 0)' % wrap(inner)
    m = re.match(r"Operator '(.+?)' cannot be applied to operands of type '(.+?)' and '(.+?)'", msg)
    if code == 'CS0019' and m:
        return fix_binary(text, m.group(1), m.group(2), m.group(3), code)
    m = re.match(r"Operator '(.+?)' is ambiguous on operands of type '(.+?)' and '(.+?)'", msg)
    if code == 'CS0034' and m:
        return fix_binary(text, m.group(1), m.group(2), m.group(3), code)
    if code == 'CS1620' and 'ref' in msg:
        return 'ref ' + text.strip()
    if code in ('CS0428', 'CS8787'):
        return '&' + text.strip()
    m = re.match(r"Constant value '(.+?)' cannot be converted to a '(.+?)'", msg)
    if code in ('CS0031', 'CS0221') and m:
        r = cast(text, short_type(m.group(2)))
        return r if COMPOUND_RE.match(text.strip()) else 'unchecked(%s)' % r
    if code == 'CS0664':
        s = text.strip()
        if re.fullmatch(r'-?[\d.]+(e[+-]?\d+)?', s):
            return s + 'f'
        return None
    m = re.match(r"Cannot convert type '(.+?)' to '(.+?)'", msg)
    if code == 'CS0030' and m and re.match(r'^[AP]\d+<', short_type(m.group(1))) and is_ptr(short_type(m.group(2))):
        # (int *)c[t][i]: a C array operand decays to a pointer to its first element
        s = text.strip()
        if s.startswith('('):
            d = 0
            for i, ch in enumerate(s):
                if ch == '(':
                    d += 1
                elif ch == ')':
                    d -= 1
                    if d == 0:
                        return s[:i + 1] + '&' + wrap(s[i + 1:].strip())
        return None
    if code == 'CS0075':
        # (tran_low_t)-x: C# reads (alias)-x as a subtraction
        mm = re.match(r'^(\([A-Za-z_]\w*\))\s*-(.*)$', text.strip(), re.S)
        if mm:
            return '%s(-%s)' % (mm.group(1), mm.group(2))
        return None
    m = re.match(r"Operator '-' cannot be applied to operand of type 'bool'", msg)
    if code == 'CS0023' and m:
        s = text.strip()
        if s.startswith('-'):
            return '-' + from_bool(s[1:].strip(), None)
        return None
    if code == 'CS9172':
        # an inline array index must be an int: x[(a == 0)], x[u]
        s = text.rstrip()
        if not s.endswith(']'):
            return None
        d = 0
        for i in range(len(s) - 1, -1, -1):
            if s[i] == ']':
                d += 1
            elif s[i] == '[':
                d -= 1
                if d == 0:
                    inner = s[i + 1:-1].strip()
                    if re.search(r'==|!=|<=|>=|&&|\|\||(?<![<-])[<>](?![<>=])|^!', inner):
                        idx = from_bool(inner, None)
                    else:
                        idx = '(int)%s' % wrap(inner)
                    return s[:i + 1] + idx + ']'
        return None
    m = re.match(r"Cannot convert type 'bool' to '(.+?)'", msg)
    if code == 'CS0030' and m:
        s = text.strip()
        if s.startswith('('):
            d = 0
            for i, ch in enumerate(s):
                if ch == '(':
                    d += 1
                elif ch == ')':
                    d -= 1
                    if d == 0:
                        return s[:i + 1] + from_bool(s[i + 1:], None)
        return None
    return None


def line_offsets(src):
    offs = [0]
    for i, ch in enumerate(src):
        if ch == '\n':
            offs.append(i + 1)
    return offs


_structs = None


def struct_names(root):
    """The structs the port declares: a struct local C leaves uninitialised stays so."""
    global _structs
    if _structs is None:
        _structs = set()
        for d, _, fs in os.walk(root):
            if os.sep + 'obj' in d or os.sep + 'bin' in d:
                continue
            for f in fs:
                if f.endswith('.cs'):
                    _structs.update(re.findall(r'\bstruct (\w+)', open(os.path.join(d, f), encoding='utf-8').read()))
    return _structs


def fix_unassigned(src, e, offs, root):
    m = re.match(r"Use of unassigned local variable '(.+?)'", e['msg'])
    if not m and e['code'] == 'CS0170':
        # the root local of the field access: vt.split[i].part_variances.none.variance
        a = offs[e['l1'] - 1] + e['c1'] - 1
        mm = re.match(r'[A-Za-z_]\w*', src[a:])
        m = mm and re.match(r'(.*)', mm.group(0))
    if not m:
        return None
    name = m.group(1)
    pos = offs[e['l1'] - 1]
    start = max(0, pos - 60000)
    seg = src[start:pos]
    # the closest preceding declaration "Type name;"
    cands = list(re.finditer(r'(?<=[\w>*\]] )%s(?=;)' % re.escape(name), seg))
    if not cands:
        return None
    c = cands[-1]
    a = start + c.end()
    # A struct is left as C leaves it, uninitialised: zeroing one costs time (choose_partitioning's
    # 64 KB v64x64 for every superblock) and C reads nothing it has not written.
    ty = re.search(r'(\w+)\s*$', seg[:c.start()])
    if ty and ty.group(1) in struct_names(root):
        return (a, a, '; Unsafe.SkipInit(out %s)' % name)
    return (a, a, ' = default')


def fix_fallout(src, a):
    """C lets the last switch section fall out of the switch; C# needs a break.
    Insert one before the brace that closes the switch."""
    d = 0
    k = a
    while k < len(src):
        ch = src[k]
        if ch == '{':
            d += 1
        elif ch == '}':
            if d == 0:
                return (k, k, 'break; ')
            d -= 1
        k += 1
    return None


def cleanup(path):
    """C's !!p: the two '!' fixes compose to 'p == null == null'."""
    import glob
    import os
    for f in glob.glob(os.path.join(path, '**', '*.cs'), recursive=True):
        s = open(f, encoding='utf-8').read()
        s2 = re.sub(r'\b([A-Za-z_][\w>.-]*) == null == null', r'\1 != null', s)
        if s2 != s:
            open(f, 'w', encoding='utf-8', newline='\n').write(s2)


# The netstandard2.1 build (the one Unity's Mono loads) has no inline arrays, so it reports
# these at the places the net8.0 build accepts; fixing them leaves both building.
NETSTANDARD_CODES = ('CS0212', 'CS1666')


def targets(csproj):
    m = re.search(r'<TargetFrameworks?>([^<]*)<', open(csproj, encoding='utf-8').read())
    return m.group(1).split(';') if m else []


def main():
    csproj = sys.argv[1]
    max_iter = int(sys.argv[2]) if len(sys.argv) > 2 else 30
    filt = sys.argv[3] if len(sys.argv) > 3 else None
    fix_loop(csproj, TFM, max_iter, filt)
    if 'netstandard2.1' in targets(csproj):
        fix_loop(csproj, 'netstandard2.1', max_iter, filt, NETSTANDARD_CODES)
    cleanup(os.path.dirname(os.path.abspath(csproj)))
    remaining = 0
    for tfm in [TFM] + (['netstandard2.1'] if 'netstandard2.1' in targets(csproj) else []):
        errs, out = build(csproj, tfm)
        if filt:
            errs = [e for e in errs if filt in e['file']]
        for e in errs[:400]:
            print('%s(%d,%d): %s %s' % (e['file'], e['l1'], e['c1'], e['code'], e['msg']))
        print('remaining (%s): %d' % (tfm, len(errs)))
        remaining += len(errs)
    print('remaining: %d' % remaining)


def fix_loop(csproj, tfm, max_iter, filt, codes=None):
    """Builds tfm and applies fixes until it builds or nothing more can be fixed. codes, if
    given, limits the fixes to those error codes."""
    for it in range(max_iter):
        errs, out = build(csproj, tfm)
        if filt:
            errs = [e for e in errs if filt in e['file']]
        if codes:
            errs = [e for e in errs if e['code'] in codes]
        counts = collections.Counter(e['code'] for e in errs)
        print('%s iter %d: %d errors %s' % (tfm, it, len(errs), dict(counts.most_common(12))), flush=True)
        if not errs:
            break
        byfile = collections.defaultdict(list)
        for e in errs:
            byfile[e['file']].append(e)
        applied = 0
        for f, es in byfile.items():
            src = open(f, encoding='utf-8').read()
            offs = line_offsets(src)
            edits = []
            for e in es:
                a = offs[e['l1'] - 1] + e['c1'] - 1
                b = offs[e['l2'] - 1] + e['c2'] - 1
                if e['code'] == 'CS8070':
                    r = fix_fallout(src, a)
                    if r:
                        edits.append(r)
                    continue
                if e['code'] in ('CS0165', 'CS0170'):
                    r = fix_unassigned(src, e, offs, os.path.dirname(os.path.abspath(csproj)))
                    if r:
                        edits.append(r)
                    continue
                txt = src[a:b]
                rep = fix_one(e, txt)
                if rep is not None and a > 0 and b < len(src) and src[a - 1] == '(' and src[b] == ')'                         and balanced_parens(rep) and paren_ok(txt):
                    rep = rep[1:-1]   # already parenthesised: if ((x != 0)) -> if (x != 0)
                if rep is not None and rep != txt:
                    edits.append((a, b, rep))
            # apply innermost/latest first, skip overlaps
            edits.sort(key=lambda x: (-x[0], x[1] - x[0]))
            taken = []
            new = src
            for a, b, rep in edits:
                if any(not (b <= ta or a >= tb) and not (a == b == ta == tb) for ta, tb in taken):
                    continue
                if a == b and any(ta == a and tb == b for ta, tb in taken):
                    continue
                new = new[:a] + rep + new[b:]
                taken.append((a, b))
                applied += 1
            if new != src:
                open(f, 'w', encoding='utf-8', newline='\n').write(new)
        print('  applied %d fixes' % applied, flush=True)
        if applied == 0:
            break


if __name__ == '__main__':
    main()
