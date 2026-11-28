# libvpx VP9 → C# port (SIPSorcery.VP9)

Tooling and records for porting the VP9 codec of
[libvpx](https://chromium.googlesource.com/webm/libvpx) to managed C# in
[`src/SIPSorcery.VP9`](../../src/SIPSorcery.VP9).

- **Pinned upstream:** `d1186e5b1` (v1.14.0), BSD-3-Clause with Google's
  patent grant. The tools expect a checkout at `C:\dev\libvpx` (beside the
  `sipsorcery` checkout); pass another path where they take one.
- **Scope:** the whole 8-bit decoder (profiles 0 and 1) and the realtime
  one-pass encoder: libvpx configured with `CONFIG_REALTIME_ONLY=1`, no high
  bit depth, no postprocessing, translated from its C kernels and with
  `CONFIG_MULTITHREAD 0`. SIMD kernels (C# `Vector128`, written afresh) and
  threads (a hand-written worker interface) go in on top, giving the same
  output as the C (see SIMD and threads).
- **One change to libvpx's behaviour:** the encoder's CBR skip test for large
  blocks loses its `|| sse == var` shortcut (see Changes from libvpx). It's
  made in the C, so the reference build and the port both have it.
- **Plan and progress:** [`diary/2026-11-28-Claude-Opus-5.5/plan.md`](diary/2026-11-28-Claude-Opus-5.5/plan.md),
  conventions in [`conventions.md`](diary/2026-11-28-Claude-Opus-5.5/conventions.md).

## Reference harness (`refharness/`)

A CMake build of the pinned libvpx with **no SIMD and no assembly**: the
`vpx_config.h` and rtcd headers in `config/rt` and `config/full` come from
`tools/gen_config.py` (upstream's `rtcd.pl` with `--arch=generic`), so every
rtcd entry is `#define`d to its `_c` kernel. That is exactly the code being
ported, which makes the build the bit-exact oracle. The files the port
changes on purpose (`tools/fixes.py`) are compiled from `refharness/fixes/`
in place of libvpx's: after changing a fix, rewrite them with
`python refharness/tools/fixes.py C:/dev/libvpx refharness/fixes` and rebuild.

Build it (Windows, VS 2022 C++ tools, CMake ≥ 3.20):

```
cmake -S refharness -B refharness/build -G "Visual Studio 17 2022" -A x64 [-DLIBVPX_DIR=C:/dev/libvpx]
cmake --build refharness/build --config Release
```

It builds two libraries and three tools:

| | |
|---|---|
| `vpx_rt` | The port's configuration, `CONFIG_REALTIME_ONLY=1`. |
| `vpx_full` | The same with `CONFIG_REALTIME_ONLY=0`, for test streams that use the tools the realtime encoder never does. |
| `vp9ref` | The oracle, on `vpx_rt`. |
| `vp9corpus` | Makes the decoder test streams, on `vpx_full`. |
| `vp9trace` | Decodes with an instrumented copy of the decoder (see Tracing). |

```
refharness/build/Release/vp9corpus refharness/scripts/corpus.txt test/SIPSorcery.VP9.TestVectors/TestVectors
refharness/build/Release/vp9ref decode test/SIPSorcery.VP9.TestVectors/TestVectors reference/decode.tsv
refharness/build/Release/vp9ref headers test/SIPSorcery.VP9.TestVectors/TestVectors reference/headers.tsv
refharness/build/Release/vp9ref encode refharness/scripts/encode.txt reference/encode.tsv [ivfdir]
refharness/build/Release/vp9ref kernels reference/kernels.tsv
refharness/build/Release/vp9ref yuv <in.ivf> <out.yuv>
```

(paths relative to this folder, except the test vectors, which are relative
to the repository root.)

- **`corpus.txt`** lists the decoder test streams, one script line each
  (keys in `src/encode_run.h`): the realtime encoder's WebRTC paths, the
  good-quality, best, two-pass and alt-ref encoder, profile 1, lossless, odd
  sizes, tiles, resize, error resilient and frame parallel modes, temporal
  and spatial layers. The IVFs are committed, so keep them small.
- **`decode.tsv`** holds the MD5 of every decoded frame of every stream
  (`DecoderCorpusTests`), **`headers.tsv`** each frame's header fields, which
  say which coding tools a stream really uses.
- **`encode.txt`** lists the encoder scripts and **`encode.tsv`** the MD5 of
  every packet the realtime encoder writes for them. The C# side
  (`test/SIPSorcery.VP9.TestVectors/EncodeScript.cs`) is a line-for-line
  mirror of `src/encode_run.c`, content generator (`src/content.c`) included,
  and must produce the same packets (`EncoderTests`).
- **`kernels.tsv`** holds the MD5 of each kernel's output on seeded inputs.
  `test/SIPSorcery.VP9.UnitTest/KernelFixtures.cs` mirrors
  `src/kernels_dsp.c` draw for draw; keep the two in step.

## Translation tools (`refharness/tools/`)

The C# is generated from the C, and every fix goes into the tools, so the
whole port regenerates. Python 3.

| Tool | |
|---|---|
| `gen_config.py` | Writes `config/rt` and `config/full`. |
| `fixes.py` | The port's deliberate changes to libvpx, made in the C: writes the fixed copies the reference build compiles (`refharness/fixes/`), and applies the same edits to the pruned tree before translation. |
| `prune.py` | Resolves the configuration's `#if`s (its `KNOWN` table), leaving only the code the port translates. Conditions on unknown macros are kept. |
| `port.py` | Which libvpx files make which `.cs` file and class, in groups (`api`, `dspdec`, `scale`, `common`, `decoder`, `dspenc`, `encoder`, and `dec`, `enc` and `all` made of them). `port.py sources` lists every file to prune; `port.py arrays` writes `vpx_ports/inline_arrays.cs`. |
| `c2cs.py` | The translator. `scan` builds a registry of the pruned C's types, structs, macros, constants and functions; translation turns each C file into C# using it (types, inline arrays for C arrays, function pointers, macro expansion, static tables, ...). |
| `patches.py` | The fixes that are particular to one place in libvpx, applied before (`<group>_pre`) and after (`<group>_post`) the generic passes. |
| `cmacros.py` | Rewrites `CHECK_MEM_ERROR` and `setjmp`/`longjmp` error handling into C# (`try`/`catch` of `VpxInternalError`). |
| `simd.py` | Points the pruned tree's rtcd headers at the SIMD kernels: each `NAME_simd` in `src/SIPSorcery.VP9/simd/*.cs` becomes the `#define` for rtcd entry `NAME`, as upstream's `rtcd.pl` would for a CPU with the instructions. Run it before the scan. |
| `fixerr.py` | Builds the project and fixes the compile errors that come from C's implicit conversions (integer promotion, `int` ↔ `bool`, pointer arithmetic) by inserting the casts C does implicitly, repeating until the build is clean. An unassigned local (CS0165) gets `= default`, or `Unsafe.SkipInit` for a struct, which `default` would zero on every call. |
| `regen.py` | All of the above for one group. |
| `mktrace.py` | Writes the instrumented decoder sources for `vp9trace`. |

Regenerating the port (Git Bash, paths relative to this folder):

```
python refharness/tools/prune.py C:/dev/libvpx <pruned> $(python refharness/tools/port.py sources)
cp refharness/config/rt/vpx_config.h refharness/config/rt/*_rtcd.h <pruned>
python refharness/tools/fixes.py <pruned> <pruned>
python refharness/tools/simd.py <pruned> ../../src/SIPSorcery.VP9
python -I refharness/tools/c2cs.py scan <pruned> <reg.json>
python refharness/tools/regen.py <pruned> <reg.json> ../../src/SIPSorcery.VP9 all
```

`all` regenerates every generated file, decoder and encoder, and
`TypeAliases.cs` (`dec` was used to bring the decoder up before the encoder
existed; with the encoder in the tree, regenerate `all`). The hand-written files, `VP9Codec.cs`,
`VP9NetVideoEndPoint.cs`, `GlobalUsings.cs`, `vpx_ports/*` (the C runtime,
`vpx_ports/mem.h` in C# and the worker threads), `simd/*` and `vpx_mem`, are
left alone, as are
`vp9_dx_iface.cs` and `vpx/vpx_codec.cs` (`patches.HAND_OWNED`). The result
builds without errors and passes the tests; a change that breaks that is a
tool bug to fix in the tools, not in the C#.

## SIMD and threads

**SIMD.** `src/SIPSorcery.VP9/simd/` holds the kernels the profiles showed
mattered: the convolutions, SAD (plain, skip, average and x4d), variance, MSE
and sub-pixel variance, the averages, hadamards, SATD and projections, the
quantisers, block error, subtraction and the loop filters. They are
`Vector128` code (SSE2 on x64, AdvSimd on Arm64), not ports of libvpx's
intrinsics, and each falls back to the `_c` kernel where `Vector128` isn't
accelerated, for sizes or arguments it doesn't take, or with the
`SIPSorcery.VP9.DisableSimd` `AppContext` switch. They must give what the C
kernels give, bit for bit: `test/SIPSorcery.VP9.UnitTest/SimdKernelTests.cs`
runs each against its `_c` kernel on random and edge-case inputs (guard bytes
around every output), and the encoder and decoder tests run with them on. The
transforms and intra predictors are still C.

**Threads.** The translation leaves libvpx's threads out (`CONFIG_MULTITHREAD
0`: no mutexes or condition variables, every worker job run on the calling
thread). `vpx_ports/worker_threads.cs` is the worker interface instead
(`patches.dec_api` installs it), and runs a job on the worker's own thread
when its hook is one libvpx runs without a lock: the encoder's tile columns
(`enc_worker_hook`, row_mt 0), its tiles' bitstream writes
(`encode_tile_worker`), the decoder's tile columns (`tile_worker_hook`, unless
`lpf_mt_opt`) and the loop filter's row workers (`loop_filter_row_worker`,
`vp9_loop_filter_worker`). `patches.threads` makes those hooks internal and
gives the loop filter's `sync_read` and `sync_write` real bodies (waiting on
`cur_sb_col`, as libvpx does under its mutex). Row based multithreading's jobs
come from queues libvpx locks, so they stay on the calling thread.
`test/SIPSorcery.VP9.TestVectors/ThreadTests.cs` checks that 2, 3 and 4
threads give the packets and frames 1 thread does, and that the decoder corpus
decodes on 4 threads to the reference MD5s.

The C oracle has neither: compare against it with one thread, and against
one thread with several.

## Changes from libvpx

`refharness/tools/fixes.py` lists them, each with its reason. There is one:

- **`vp9_pickmode.c`, `model_rd_for_sb_y_large`: no `|| sse == var` in the
  DC skip test.** In CBR (blocks of 32x32 and up at speed 7 and above), libvpx
  takes each transform block's DC as quantised to zero when it's under
  `dc_thr`, or when the residual over the whole block sums to nearly nothing.
  Two flat areas of one block changing by equal and opposite amounts (a test
  card's barcode cells swapping black and white) make the sum cancel while
  each 8x8 block holds only DC, so the whole block is coded as skipped and
  keeps the previous frame's pixels. libaom has the same shortcut. Found with
  TranscodeLoop (`benchmarks/TranscodeLoop/README.md`, "vp9.net's stale
  blocks"); `StaleBlockTests` checks it, and the encoder script `enc-s7-cells`
  (content kind 4) is where the fixed and upstream builds differ. With the
  fix, the other 43 scripts give the same 789 packets as upstream.

The fixed copies in `refharness/fixes/` are generated: change `fixes.py`,
rerun it, rebuild the reference, rewrite `reference/encode.tsv` and
regenerate the port.

## Tracing

When a stream does not match, `vp9trace` and the C# hooks find the first
divergence. `python refharness/tools/mktrace.py` (from `refharness/`) writes
instrumented copies of the decoder into `refharness/trace/`, which the CMake
build compiles into `vpx_trace` and `vp9trace`. They log every bool decoder
read (`r <prob> <bit>`), every block (`b <mi_row> <mi_col> <bsize>`), every
frame and hashes of the frame context at its load, after the compressed
header and at the end of the frame.

`regen.py ... --trace` copies `refharness/trace/cs/dbg.cs` and
`TraceTests.cs` into the C# projects and adds the same hooks
(`patches.dbg_hooks`). Then:

```
refharness/build/Release/vp9trace <in.ivf> c.txt [packets]
VP9_TRACE_STREAM=<name>.ivf VP9_TRACE_OUT=$PWD/cs.txt dotnet test ../../test/SIPSorcery.VP9.TestVectors --filter TraceTests
```

and diff `c.txt` against `cs.txt`. A plain regeneration takes the hooks out
again; they are never committed in the library.
