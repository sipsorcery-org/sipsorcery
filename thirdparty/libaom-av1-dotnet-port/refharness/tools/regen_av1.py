#!/usr/bin/env python3
"""regen_av1.py - regenerates the translated C# of SIPSorcery.AV1's decoder from libaom end to end:

  prune.py            the decoder's sources, preprocessed to one configuration
  prep_av1.py         the C forms c2cs.py doesn't read, rewritten
  config/dec          its rtcd headers (C kernels only), from build.sh
  simd.py             points the rtcd entries at the kernels in Decoder/simd
  c2cs.py scan        the registry of types, macros and functions
  port_av1.py gen     every file
  c2cs.py aliases     TypeAliases.cs
  patches_av1.pre, cmacros.py, fixerr.py, patches_av1.post

Usage: regen_av1.py <libaom dir> <SIPSorcery.AV1 dir> <work dir> [--no-build | --pre-fixerr]
"""
import os
import shutil
import subprocess
import sys

os.environ['PORT_CODEC'] = 'AV1'
os.environ['PORT_TFM'] = 'net10.0'
TOOLS = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, TOOLS)
libaom, project, work = (os.path.abspath(a) for a in sys.argv[1:4])
os.environ['LIBAOM_DIR'] = libaom
import patches_av1 as patches  # noqa: E402  (puts the VP9 port's tools on sys.path)
import port_av1  # noqa: E402

VP9_TOOLS = patches.VP9_TOOLS
os.environ['PYTHONPATH'] = VP9_TOOLS
CONFIG = os.path.join(TOOLS, '..', 'config', 'dec')


def run(tool, *args, **kw):
    folder = TOOLS if tool.endswith('_av1.py') else VP9_TOOLS
    subprocess.run([sys.executable, os.path.join(folder, tool)] + list(args), check=True, **kw)


root = os.path.join(project, 'Decoder')
pruned, reg = os.path.join(work, 'pruned'), os.path.join(work, 'reg.json')
shutil.rmtree(pruned, ignore_errors=True)
os.makedirs(work, exist_ok=True)
os.makedirs(os.path.join(root, 'aom_ports'), exist_ok=True)
run('prune.py', libaom, pruned, *port_av1.port.sources(), stdout=subprocess.DEVNULL)
run('prep_av1.py', libaom, pruned)
for f in os.listdir(CONFIG):
    if f.endswith('_rtcd.h'):
        shutil.copy(os.path.join(CONFIG, f), pruned)
patches.c_source(pruned)
run('simd.py', pruned, root)
run('c2cs.py', 'scan', pruned, reg)

run('port_av1.py', 'gen', pruned, reg, root, 'all', '--force')
run('port_av1.py', 'arrays', os.path.join(root, 'aom_ports', 'inline_arrays.cs'))
run('c2cs.py', 'aliases', reg, os.path.join(root, 'TypeAliases.cs'))

os.chdir(root)
if '--no-build' in sys.argv:
    sys.exit()
patches.pre()
run('cmacros.py', *[f for f in patches.all_cs() if 'CHECK_MEM_ERROR' in patches.read(f) or 'setjmp(' in patches.read(f)])
if '--pre-fixerr' in sys.argv:
    sys.exit()
run('fixerr.py', os.path.join(project, 'SIPSorcery.AV1.csproj'), '60')
patches.post()
