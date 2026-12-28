#!/usr/bin/env python3
"""regen_vp8.py - regenerates the translated C# of SIPSorcery.VP8 from libvpx end to end:

  prune.py            the realtime build's sources, preprocessed to one configuration
  patches_vp8.threads the thread functions' and semaphores' platform forms
  config/rt           its vpx_config.h and rtcd headers (C kernels only)
  simd.py             points the rtcd entries at the kernels in SIPSorcery.VP8/simd
  c2cs.py scan        the registry of types, macros and functions
  port_vp8.py gen     every file but patches_vp8.HAND_OWNED
  c2cs.py aliases     TypeAliases.cs
  patches_vp8.pre, cmacros.py, fixerr.py, patches_vp8.post

Usage: regen_vp8.py <libvpx dir> <SIPSorcery.VP8 dir> <work dir> [--no-build]
  --no-build stops before cmacros.py: for looking at the raw translation
"""
import os
import shutil
import subprocess
import sys

os.environ['PORT_CODEC'] = 'VP8'
TOOLS = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, TOOLS)
import patches_vp8 as patches  # noqa: E402  (puts the VP9 port's tools on sys.path)
import port_vp8  # noqa: E402

VP9_TOOLS = patches.VP9_TOOLS
CONFIG = os.path.join(TOOLS, '..', 'config', 'rt')


def run(tool, *args, **kw):
    folder = TOOLS if tool.endswith('_vp8.py') else VP9_TOOLS
    subprocess.run([sys.executable, os.path.join(folder, tool)] + list(args), check=True, **kw)


libvpx, root, work = (os.path.abspath(a) for a in sys.argv[1:4])
os.environ['LIBVPX_DIR'] = libvpx
pruned, reg = os.path.join(work, 'pruned'), os.path.join(work, 'reg.json')
shutil.rmtree(pruned, ignore_errors=True)
os.makedirs(work, exist_ok=True)
run('prune.py', libvpx, pruned, *port_vp8.port.sources(), stdout=subprocess.DEVNULL)
for f in os.listdir(CONFIG):
    if f.endswith('.h'):
        shutil.copy(os.path.join(CONFIG, f), pruned)
patches.threads(pruned)
run('simd.py', pruned, root)
run('c2cs.py', 'scan', pruned, reg)

owned = {f: open(os.path.join(root, f), 'rb').read() for f in patches.HAND_OWNED}
run('port_vp8.py', 'gen', pruned, reg, root, 'all', '--force', stdout=subprocess.DEVNULL)
for f, data in owned.items():
    open(os.path.join(root, f), 'wb').write(data)
run('port_vp8.py', 'arrays', os.path.join(root, 'vpx_ports', 'inline_arrays.cs'))
run('c2cs.py', 'aliases', reg, os.path.join(root, 'TypeAliases.cs'))

os.chdir(root)
patches.pre()
if '--no-build' in sys.argv:
    sys.exit()
run('cmacros.py', *[f for f in patches.all_cs() if 'CHECK_MEM_ERROR' in patches.read(f) or 'setjmp(' in patches.read(f)])
run('fixerr.py', os.path.join(root, 'SIPSorcery.VP8.csproj'), '40')
patches.post()
