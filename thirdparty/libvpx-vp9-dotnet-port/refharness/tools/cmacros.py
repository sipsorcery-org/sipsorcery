#!/usr/bin/env python3
"""cmacros.py - rewrites the C statement macros c2cs.py keeps by name into
plain C# (run from src/Codecs/SIPSorcery.VP9 after a regeneration):

  CHECK_MEM_ERROR(err, lval, expr);
      -> Debug.Assert((err)->setjmp != 0); lval = expr;
         if (lval == null) vpx_internal_error(err, VPX_CODEC_MEM_ERROR, "Failed to allocate lval");

  if (setjmp(X.jmp)) { HANDLER } REST-OF-BLOCK
      -> try { REST-OF-BLOCK }
         catch (VpxInternalError e) when (e.Info == &X) { HANDLER }

vpx_internal_error only throws when X.setjmp is set, as C only longjmps then,
and the filter sends each error to the handler of the error_info it was raised
on, as longjmp(info->jmp) does.

Usage: cmacros.py file.cs [file.cs ...]
"""
import os
import re
import sys

AV1 = os.environ.get('PORT_CODEC') == 'AV1'   # libaom's names: AOM_CHECK_MEM_ERROR, aom_internal_error


def match_paren(s, i):
    """s[i] is '(' / '{' / '['; return the index of its partner."""
    pairs = {'(': ')', '{': '}', '[': ']'}
    stack = []
    k = i
    while k < len(s):
        c = s[k]
        if s[k:k + 2] == '//':
            k = s.index('\n', k)
            continue
        elif s[k:k + 2] == '/*':
            k = s.index('*/', k) + 2
            continue
        elif c in '"\'':
            q = c
            k += 1
            while s[k] != q:
                if s[k] == '\\':
                    k += 1
                k += 1
        elif c in pairs:
            stack.append(pairs[c])
        elif c in ')}]':
            if stack.pop() != c:
                raise ValueError('unbalanced at %d' % k)
            if not stack:
                return k
        k += 1
    raise ValueError('no match for %d' % i)


def split_args(a):
    out, depth, cur = [], 0, ''
    for c in a:
        if c in '([{':
            depth += 1
        elif c in ')]}':
            depth -= 1
        if c == ',' and depth == 0:
            out.append(cur.strip())
            cur = ''
        else:
            cur += c
    out.append(cur.strip())
    return out


def check_mem_error(s):
    while True:
        m = re.search(r'\b(?:AOM_)?CHECK_MEM_ERROR\(', s)
        if not m:
            return s
        o = m.end() - 1
        c = match_paren(s, o)
        err, lval, expr = split_args(s[o + 1:c])
        expr = ' '.join(expr.split())
        end = c + 1
        if s[end:end + 1] == ';':
            end += 1
        rep = ('{ Debug.Assert((%s)->setjmp != 0); %s = %s; '
               'if (%s == null) vpx_internal_error(%s, VPX_CODEC_MEM_ERROR, "Failed to allocate %s"); }'
               % (err, lval, expr, lval, err, lval.replace('"', '\\"')))
        if AV1:
            rep = rep.replace('vpx_internal_error', 'aom_internal_error').replace('VPX_CODEC', 'AOM_CODEC')
        s = s[:m.start()] + rep + s[end:]


def setjmp(s):
    while True:
        m = re.search(r'\bif\s*\(\s*setjmp\((.*?)(\.|->)jmp\)\)\s*\{', s)
        if not m:
            return s
        info = ('&' if m.group(2) == '.' else '') + m.group(1).strip()
        hb = m.end() - 1
        he = match_paren(s, hb)
        handler = s[hb + 1:he]
        # the enclosing block: walk back to the '{' that is not closed before m
        depth = 0
        k = m.start() - 1
        while True:
            c = s[k]
            if c == '}':
                depth += 1
            elif c == '{':
                if depth == 0:
                    break
                depth -= 1
            k -= 1
        be = match_paren(s, k)
        rest = s[he + 1:be]
        line_start = s.rfind('\n', 0, m.start()) + 1
        ind = s[line_start:m.start()]
        rep = ('try\n%s{%s\n%s}\n%scatch (%s e) when (e.Info == %s)\n%s{%s}\n'
               % (ind, rest.rstrip(), ind, ind, 'AomInternalError' if AV1 else 'VpxInternalError', info, ind, handler))
        s = s[:m.start()] + rep + s[be:]


if __name__ == '__main__':
    for f in sys.argv[1:]:
        t = open(f, encoding='utf-8').read()
        t2 = setjmp(check_mem_error(t))
        if t2 != t:
            open(f, 'w', encoding='utf-8', newline='\n').write(t2)
            print('rewrote', f)
