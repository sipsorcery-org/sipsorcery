#!/usr/bin/env python3
"""regen.py - regenerates the translated C# of one port.py group end to end:

  port.py gen (all files of the group except patches.HAND_OWNED)
  port.py arrays-netstandard, simd.py fallback (netstandard/, the netstandard2.1 build's)
  patches.py <group>_pre, cmacros.py, fixerr.py, patches.py <group>_post
  [--trace: trace/cs/dbg.cs and TraceTests.cs copied in, then patches.py dbg_hooks]

Usage: regen.py <pruned> <reg.json> <SIPSorcery.VP9 dir> <group> [--trace]
"""
import os
import shutil
import subprocess
import sys

TOOLS = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, TOOLS)
import patches  # noqa: E402


def repo_root(start):
    """The checkout that holds test/SIPSorcery.VP9.TestVectors: the nearest folder above start
    that has it (start is src/Codecs/SIPSorcery.VP9 in a checkout), else the one these tools are in."""
    d = start
    while True:
        if os.path.isdir(os.path.join(d, 'test', 'SIPSorcery.VP9.TestVectors')):
            return d
        parent = os.path.dirname(d)
        if parent == d:
            return os.path.abspath(os.path.join(TOOLS, '..', '..', '..', '..'))
        d = parent


pruned, reg, root, group = sys.argv[1:5]
trace = '--trace' in sys.argv
root = os.path.abspath(root)
trace_tests = os.path.join(repo_root(root), 'test', 'SIPSorcery.VP9.TestVectors', 'TraceTests.cs')
keep = os.path.join(os.path.dirname(root), '.regen-keep')
os.makedirs(keep, exist_ok=True)
for f in patches.HAND_OWNED:
    shutil.copy(os.path.join(root, f), os.path.join(keep, f.replace('/', '_')))
subprocess.run([sys.executable, os.path.join(TOOLS, 'port.py'), 'gen', pruned, reg, root, group, '--force'],
               check=True, stdout=subprocess.DEVNULL)
for f in patches.HAND_OWNED:
    shutil.copy(os.path.join(keep, f.replace('/', '_')), os.path.join(root, f))
shutil.rmtree(keep)
# The netstandard2.1 build's stand-ins: the inline arrays without [InlineArray], and each SIMD
# kernel's name calling its C kernel.
subprocess.run([sys.executable, os.path.join(TOOLS, 'port.py'), 'arrays-netstandard',
                os.path.join(root, 'netstandard', 'inline_arrays.cs')], check=True)
subprocess.run([sys.executable, os.path.join(TOOLS, 'simd.py'), 'fallback', root,
                os.path.join(root, 'netstandard', 'simd_c.cs')], check=True, stdout=subprocess.DEVNULL)
if group == 'all':
    # the C typedef names (with the encoder in, none are left out)
    subprocess.run([sys.executable, '-I', os.path.join(TOOLS, 'c2cs.py'), 'aliases', reg,
                    os.path.join(root, 'TypeAliases.cs')], check=True)

os.chdir(root)
getattr(patches, group + '_pre')()
macro_files = [f for f in patches.all_cs() if 'CHECK_MEM_ERROR' in patches.read(f) or 'setjmp(' in patches.read(f)]
subprocess.run([sys.executable, os.path.join(TOOLS, 'cmacros.py')] + macro_files, check=True)
subprocess.run([sys.executable, os.path.join(TOOLS, 'fixerr.py'), os.path.join(root, 'SIPSorcery.VP9.csproj'), '40'], check=True)
getattr(patches, group + '_post')()
if trace:
    # The C# side of vp9trace: the dbg class, the hooks, and the test that writes a trace.
    # Never committed; a plain regeneration leaves them out again.
    cs = os.path.join(os.path.dirname(TOOLS), 'trace', 'cs')
    shutil.copy(os.path.join(cs, 'dbg.cs'), os.path.join(root, 'vpx_ports', 'dbg.cs'))
    shutil.copy(os.path.join(cs, 'TraceTests.cs'), trace_tests)
    patches.dbg_hooks()
else:
    for f in (os.path.join(root, 'vpx_ports', 'dbg.cs'), trace_tests):
        if os.path.exists(f):
            os.remove(f)
