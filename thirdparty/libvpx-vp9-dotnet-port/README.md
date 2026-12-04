# libvpx VP9 → C# port (SIPSorcery.VP9)

Tooling and records for porting the VP9 codec of
[libvpx](https://chromium.googlesource.com/webm/libvpx) to managed C# in
[`src/Codecs/SIPSorcery.VP9`](../../src/Codecs/SIPSorcery.VP9).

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
| `port.py` | Which libvpx files make which `.cs` file and class, in groups (`api`, `dspdec`, `scale`, `common`, `decoder`, `dspenc`, `encoder`, and `dec`, `enc` and `all` made of them). `port.py sources` lists every file to prune; `port.py arrays` writes `vpx_ports/inline_arrays.cs`, and `port.py arrays-netstandard` the netstandard2.1 build's `netstandard/inline_arrays.cs` (the same arrays as nested structs, without `[InlineArray]`). |
| `c2cs.py` | The translator. `scan` builds a registry of the pruned C's types, structs, macros, constants and functions; translation turns each C file into C# using it (types, inline arrays for C arrays, function pointers, macro expansion, static tables, ...). |
| `patches.py` | The fixes that are particular to one place in libvpx, applied before (`<group>_pre`) and after (`<group>_post`) the generic passes. `discarded_reads` (after) drops reads through a pointer whose value is thrown away (`(void)p->f`, `0 * p->f`): Roslyn compiles each to a load of the whole struct, which Mono copies onto the stack (937 KB for `VP9_COMP`). `StackFrameTests` checks the IL for any that come back. |
| `cmacros.py` | Rewrites `CHECK_MEM_ERROR` and `setjmp`/`longjmp` error handling into C# (`try`/`catch` of `VpxInternalError`). |
| `simd.py` | Points the pruned tree's rtcd headers at the SIMD kernels: each `NAME_simd` in `src/Codecs/SIPSorcery.VP9/simd/*.cs` becomes the `#define` for rtcd entry `NAME`, as upstream's `rtcd.pl` would for a CPU with the instructions. Run it before the scan. `simd.py fallback` writes the netstandard2.1 build's `netstandard/simd_c.cs`, each `NAME_simd` calling `NAME_c`. |
| `fixerr.py` | Builds the project and fixes the compile errors that come from C's implicit conversions (integer promotion, `int` ↔ `bool`, pointer arithmetic) by inserting the casts C does implicitly, repeating until the build is clean. An unassigned local (CS0165) gets `= default`, or `Unsafe.SkipInit` for a struct, which `default` would zero on every call. Then it builds netstandard2.1, where an inline array's element is an indexer's `ref` rather than a variable: `&a[i]` (CS0212) becomes `addr(ref a[i])`, and a fixed buffer in one (CS1666) is reached through `addr(ref a[i])->buf`. |
| `regen.py` | All of the above for one group. |
| `mktrace.py` | Writes the instrumented decoder sources for `vp9trace`. |

Regenerating the port (Git Bash, paths relative to this folder):

```
python refharness/tools/prune.py C:/dev/libvpx <pruned> $(python refharness/tools/port.py sources | tr -d '\r')
cp refharness/config/rt/vpx_config.h refharness/config/rt/*_rtcd.h <pruned>
python refharness/tools/fixes.py <pruned> <pruned>
python refharness/tools/simd.py <pruned> ../../src/Codecs/SIPSorcery.VP9
python -I refharness/tools/c2cs.py scan <pruned> <reg.json>
python refharness/tools/regen.py <pruned> <reg.json> ../../src/Codecs/SIPSorcery.VP9 all
```

`all` regenerates every generated file, decoder and encoder, and
`TypeAliases.cs` (`dec` was used to bring the decoder up before the encoder
existed; with the encoder in the tree, regenerate `all`). The hand-written files, `VP9Codec.cs`,
`VP9NetVideoEndPoint.cs`, `GlobalUsings.cs`, `vpx_ports/*` (the C runtime,
`vpx_ports/mem.h` in C# and the worker threads), `simd/*`, `vpx_mem` and
`netstandard/polyfills.cs` (the APIs netstandard2.1 lacks), are left alone, as are
`vp9_dx_iface.cs` and `vpx/vpx_codec.cs` (`patches.HAND_OWNED`). The result
builds without errors and passes the tests; a change that breaks that is a
tool bug to fix in the tools, not in the C#.

## SIMD and threads

**SIMD.** `src/Codecs/SIPSorcery.VP9/simd/` holds the kernels the profiles showed
mattered: the convolutions, SAD (plain, skip, average and x4d), variance, MSE
and sub-pixel variance, the averages, hadamards, SATD and projections, the
quantisers, block error, subtraction, the loop filters, the 4x4 and 8x8
DCTs (forward and inverse) and the intra predictors. They are
`Vector128` code (SSE2 on x64, AdvSimd on Arm64), not ports of libvpx's
intrinsics, and each falls back to the `_c` kernel where `Vector128` isn't
accelerated, for sizes or arguments it doesn't take, or with the
`SIPSorcery.VP9.DisableSimd` `AppContext` switch. They must give what the C
kernels give, bit for bit: `test/SIPSorcery.VP9.UnitTest/SimdKernelTests.cs`
runs each against its `_c` kernel on random and edge-case inputs (guard bytes
around every output), and the encoder and decoder tests run with them on. The
sub-pixel variances use SSSE3's `pmaddubsw` (AVX2 for 32 and 64 wide blocks)
where there is one, else 16-bit lanes.

**Threads.** The translation leaves libvpx's threads out (`CONFIG_MULTITHREAD
0`: no mutexes or condition variables, every worker job run on the calling
thread). `vpx_ports/worker_threads.cs` is the worker interface instead
(`patches.dec_api` installs it), and runs a job on the worker's own thread
when its hook is one libvpx runs without a lock, or one whose locks it
stands in for: the encoder's tile columns (`enc_worker_hook`, row_mt 0), row
based multithreading's workers (`enc_row_mt_worker_hook`: the job queues are
taken from by compare-and-swap, and `row_mt_sync_read` and `_write` wait on
`cur_col`), its tiles' bitstream writes (`encode_tile_worker`), the decoder's
tile columns (`tile_worker_hook`, unless `lpf_mt_opt`) and the loop filter's
row workers (`loop_filter_row_worker`, `vp9_loop_filter_worker`).
`patches.threads` makes those hooks internal and gives the sync functions real
bodies (the loop filter's wait a superblock at a time on `cur_sb_col`, where
libvpx syncs every 1 to 4). It also lets the loop filter use every worker
(libvpx stops at the tile columns), and has the encoder pack the bitstream on
a thread of its own while the loop filter runs on the workers the pack
doesn't use (`worker_threads.pack_bitstream`): libvpx filters and then packs,
and the two share nothing either one writes.
`test/SIPSorcery.VP9.TestVectors/ThreadTests.cs` checks that 2, 3 and 4
threads give the packets and frames 1 thread does (row_mt 0), that row based
multithreading gives the same packets on 3, 4 and 8 threads as on 2, and that
the decoder corpus decodes on 4 threads to the reference MD5s.

The C oracle has no threads: it runs every job on the calling thread, in
turn, so with row based multithreading its first worker takes every row.
Without row based multithreading compare against it with one thread, and
against one thread with several. With it (`rowmt=1`), a row comes out the
same whichever worker encodes it, but not as with one thread (with row_mt and
more than one thread libvpx turns `adaptive_rd_thresh` off, or at speed 8 and
up, and with layers from speed 7, keeps its thresholds a superblock row at a
time), so the oracle's `threads=n rowmt=1` scripts are what the port's threads
must give (`enc-rowmt-*`).

## Changes from libvpx

`refharness/tools/fixes.py` lists them, each with its reason. Two change what
the encoder writes:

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
  (content kind 4) is where the fixed and upstream builds differ.
- **`vp9_pickmode.c`, `find_predictors`: `mv_best_ref_index` reset with
  `pred_mv_sad`.** `vp9_mv_pred` picks which of a reference's candidate
  vectors starts the new motion search, but it is skipped for a scaled
  reference (the frames after a resize, a spatial layer's reference to the
  one below), and the search then starts from whatever the last block to run
  it left, in another block or another frame. With row based multithreading
  that is whichever row the worker's `MACROBLOCK` last encoded, and the last
  worker's is `cpi->td`'s, which every worker's is copied from at the next
  frame, so the frame after a resize came out one of two ways run to run
  (`enc-rowmt-resize`). Reset, the search starts from the nearest vector, as
  the oracle's row based scripts already did (its first worker takes every
  row, starting each frame from `cpi->td`'s zeroes), so none of them changed.
  `enc-s7-resize` (one thread) differs from upstream from its seventh packet.

One makes the reference build do what libvpx's threaded builds do:

- **`vp9_encodeframe.c`, `vp9_init_tile_data`, and `vp9_multi_thread.c`,
  `vp9_row_mt_mem_dealloc`: the tiles' `row_base_thresh_freq_fact` set to
  NULL and freed.** Row based multithreading's per-row thresholds (allocated
  when `adaptive_rd_thresh_row_mt` is on: speed 8 and up, and with layers
  from speed 7) are set to NULL for new tiles and freed with them only
  `#if CONFIG_MULTITHREAD`. Without the first the reference build reads
  whatever `malloc` left there; without the second both builds leak them.

And one is the reference build's alone (`REFERENCE_FIXES`), standing in for
the threads it doesn't have:

- **`vp9_thread_common.c`, `loop_filter_rows_mt`: one worker.** The reference
  build runs the loop filter's row workers one after another and its
  `sync_read` doesn't wait, so with more than one worker a superblock row is
  filtered before the row above it, from the edge's unfiltered pixels, and
  every encode with threads drifts from the second inter frame on. One worker
  filters the rows in order, the frame libvpx's threads give. The port
  filters on real threads, each row waiting on the one above.

Of the 50 scripts (891 packets), the 42 without threads other than those two
give the same 779 packets as upstream.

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
