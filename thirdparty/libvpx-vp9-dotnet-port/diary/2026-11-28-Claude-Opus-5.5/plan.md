# libvpx VP9 → C# port plan (SIPSorcery.VP9)

Started 28 Nov 2026 by Claude Opus 5.5 (Anthropic AI assistant, model:
claude-opus-5-5), commissioned by Aaron Clauson. Aaron asked for the whole port
in one go on a new branch (`vp9-port`), without stopping for confirmation and
without committing along the way.

## Progress

Newest last. Each step records what landed, how it was checked, and anything
the next step needs to know.

- **P0.1/P0.2 — harness and skeleton.** `vpx_rt`/`vpx_full` C-only builds,
  `vp9ref` (decode, headers, yuv, encode, kernels) and `vp9corpus`; the
  translation pipeline in `refharness/tools` (`prune.py` → `c2cs.py` →
  `patches.py` → `cmacros.py` → `fixerr.py`, driven by `regen.py`). The 49
  corpus IVFs and `reference/decode.tsv` (651 rows) are in place.
- **C1/C2/D1 — decoder bit-exact.** The whole decoder group regenerates from
  the pruned C with `regen.py ... dec` and builds on net8/9/10. All 49 corpus
  streams match the C decoder on every frame MD5 (Debug and Release, repeated
  runs stable, no leaked allocations). The divergences found with the trace
  harness (`vp9trace` + `TraceTests`, a line per bool read / block / frame
  context hash) were all translation-level, each fixed in the tools so the
  next regeneration keeps the fix:
  - `!!x` and `x == 0` rewrites without parentheses changed precedence
    (`1 >> !!(p & V)`): fixerr now always parenthesizes its boolean rewrites.
  - `vp9_zero(a)` on a fixed buffer or stackalloc array cleared one element:
    `patches.zero_arrays` turns those into a memset of the declared size and
    the `T*` overload is gone.
  - struct initializers (`default_tx_probs`, `default_nmv_context`) kept only
    the first value of each brace: `c2cs.flatten_typed` walks fields and
    arrays with C's brace elision.
  - `&p->buf` on a C# fixed buffer takes the address of a temporary copy of
    the element pointer (stack garbage, and `memset(&cm->ref_frame_map, -1)`
    wrote over the stack): `patches.addr_fixed` drops the `&`.
- **E1–E4 — encoder byte-exact.** The encoder group (`vpx_dsp` encoder
  kernels and 39 `vp9/encoder` files, `vp9_cx_iface`, `vpx_encoder`) is
  generated with the decoder by `regen.py ... all`, which now regenerates the
  whole port; the decoder still matches all 49 streams afterwards. Getting it
  to compile took generic translator work rather than hand edits:
  - macros that a file `#define`s, uses and `#undef`s (the partition models,
    `encodeframe`'s feature lists, `mcomp`'s `CHECK_BETTER` family) are
    expanded in file order with the definitions in force at each point
    (`c2cs.inline_scoped_macros`);
  - adjacent string literals merge, so `ERROR("..." "...")` expands;
  - local arrays of structs with initializers, `static` tables inside
    functions, tables of function pointers and of strings, `typedef R (f)(...)`
    function types, `nint` fixed buffers (as inline arrays), and the
    `(*fp)(args)` call form all translate;
  - the libvpx API's `va_list` controls are a single `nint` argument, each
    control's `va_arg` type picked from `vp8cx.h` (`patches.enc_cx`).
  Two runtime fixes: `ENABLE_KF_DENOISE` is commented out in
  `vp9_encoder.h`, so `prune.py` must treat it as undefined (it had been
  pruned in); and `struct PC_TREE *split[4]` inside `PC_TREE` can't be the
  generic `P4<PC_TREE>` (the CLR's type loader rejects a struct whose layout
  holds a generic instantiation over itself), so it is a plain
  `PC_TREE_P4`. After those, **every packet of all 36 encoder scripts matched
  the C encoder on the first run**; 7 longer scripts (60–120 frames, VGA and
  720p, 3x3 SVC) were added and match too: 43 scripts, 789 packets. Every
  packet decodes with the ported decoder and the encoder frees all its
  memory.
- **Kernel fixtures.** `vp9ref kernels` (7032 rows) and
  `SIPSorcery.VP9.UnitTest/KernelFixtures.cs` replaying them: all match.
  The function tables will take SIMD kernels later; these are their check.
- **I1 — wire-up.** `VP9Codec` (`IVideoEncoder`: encode I420/BGR(A)/RGB(A),
  realtime CBR as libwebrtc configures libvpx, arrival-time timestamps,
  bitrate and size changes, forced key frames; decode to I420/BGR/RGB, profile
  1 point sampled to 4:2:0, `KeyFrameRequired`) and `VP9NetVideoEndPoint`
  (`IVideoSink`, from `H264NetVideoEndPoint`). vp9.net is offered in
  `WebRTCGetStartedCodecs` and `WebRTCClientCodecs`. Checked live in the
  desktop app's Chromium both ways: Chromium decodes vp9.net's 640x480 stream,
  and vp9.net decodes Chromium's. Not added to `Libraries.slnf` or the NuGet
  workflow: publishing is Aaron's call.
- **Speed (not tuned).** Release, one thread, 640x480: encode 47 ms a frame
  at speed 7, 34 at speed 9 (the C-only reference build: about 30 at speed
  7); decode 9 ms. SIMD kernels behind the rtcd tables are the next step for
  speed.
- **Tracing.** The C# trace hooks (`dbg.cs`, `TraceTests.cs`) moved to
  `refharness/trace/cs`; `regen.py --trace` copies them in and applies
  `patches.dbg_hooks`, a plain regeneration removes them.
- **Reproducible.** From a fresh `prune.py` and `c2cs.py scan`, `regen.py ...
  all` writes a tree identical to the one in `src/SIPSorcery.VP9` (`diff -r`
  empty). The file headers name the libvpx-relative path wherever the pruned
  tree is (`c2cs.file_header`).
- **TranscodeLoop.** vp9.net is in `benchmarks/TranscodeLoop` as a decoder
  and an encoder. Browser VP9 → vp9.net → vp9.net → browser at 640x480: no
  errors, decode 3.1 ms, encode 12.8 ms a frame on the test card, and a 25 s
  run passes once the JIT has warmed up (the first six encodes take 85 to
  330 ms). At 720p encoding takes 35 ms, so 1 frame in 5 is skipped. The
  BGR encode path now converts into a reused native buffer: gen 2
  collections in a 25 s run went from 58 to 2.
- **Debug run.** Run in Debug, the tests hit libvpx's own `assert`s
  (translated to `Debug.Assert`). `enc-s7-ts2`/`ts3` failed
  `vp9_svc_assert_constraints_pattern`, and so did a Debug build of the C
  harness: the harness drove temporal layers with frame flags while leaving
  `temporal_layering_mode` at NOLAYERING. It now uses BYPASS, as
  `vpx_temporal_svc_encoder` does. Regenerated `encode.tsv` (only those two
  scripts changed), the corpus (only `rt-s7-ts2/ts3.ivf` changed),
  `decode.tsv` and `headers.tsv`. The test-vector classes now run one at a time
  (`AssemblyInfo.cs`): their leak check reads vpx_mem's process-wide live
  count.
- **S1 — SIMD kernels.** Aaron's goal: 1080p at 30 fps. Profiled at 1080p
  (EventPipe sample profiler) and wrote `Vector128` kernels for what showed:
  convolutions, SAD (plain, skip, avg, x4d), variance/MSE/sub-pixel variance,
  averages, hadamards, SATD, projections, quantisers, block error,
  subtraction and the loop filters (`src/SIPSorcery.VP9/simd/`, 150 rtcd
  entries). `tools/simd.py` points the rtcd `#define`s at them before the scan,
  so the generated call sites name the SIMD kernel, as upstream's rtcd does
  for a CPU with the instructions. Each kernel falls back to its `_c` kernel
  where it doesn't apply; `SIPSorcery.VP9.DisableSimd` turns them all off.
  `SimdKernelTests` runs each against its `_c` kernel (random and edge-case
  inputs, guard bytes around outputs). It found one bug the encoder tests had
  only shown as a crash: the eob in `vp9_quantize_fp_simd` came out one short,
  as libvpx's iscan tables hold scan position + 1. fixerr now gives an
  unassigned struct local `Unsafe.SkipInit` rather than `= default` (which
  zeroed the whole `v64x64` variance tree on every `choose_partitioning`
  call). One thread,
  1080p, the encoder benchmark's picture: encode 312 → 48.7 ms a frame at
  speed 7, decode 58.7 → 9.7 ms. The transforms and intra predictors are
  still C (fdct8x8 is the largest kernel left, about 6% of the encode).
- **T1 — threads.** `vpx_ports/worker_threads.cs` is the worker interface:
  a job whose hook libvpx runs without a lock goes to the worker's own thread
  (encoder tile columns with row_mt 0, the tiles' bitstream writes, decoder
  tile columns unless `lpf_mt_opt`, the loop filter's row workers); the rest
  run on the calling thread as before. `patches.threads` makes those hooks
  internal and gives `sync_read`/`sync_write` real bodies. That fixed a latent
  fault: with more than one worker the encoder (and a threaded decoder) used
  `vp9_loop_filter_frame_mt`, whose row workers, run one after the other
  without their sync, filtered superblock rows before the rows above them.
  `ThreadTests`: 2, 3 and 4 threads give the packets 1 thread does over seven
  scripts (720p and 1080p, speeds 5 to 9, a resize, 3x3 SVC), and the frames
  decode the same on threads; the 49 corpus streams decode on 4 threads to the
  reference MD5s. 1080p with 4 tile columns: encode 48.7 ms (1 thread), 28.0
  (2), 16.4 (4, 61 fps); decode 9.7, 5.4, 3.1 ms (318 fps). Row based
  multithreading stays on one thread (its job queues are locked in libvpx),
  so `VP9Codec` turns it off and picks threads and tile columns as
  libwebrtc does (4 from 720p with more than 4 cores, 2 from 360p).
- **TranscodeLoop at 1080p30.** Browser VP9 → vp9.net → vp9.net → browser:
  decode 13–14 ms a frame (to BGR), encode 17.7–19.7 ms (p95 ≤ 23 ms) on 4
  threads, so it keeps up; frames are skipped only while the JIT warms up.
  The runs don't pass, because page B can't read the test card's strip in
  some of vp9.net's frames (about 300 in 30 s at 720p, the same on 1 thread
  as on 4, so not the threads). It looks like the stale blocks
  TranscodeLoop's README records for Chromium's own libvpx VP9 encoder at
  720p: vp9.net is configured the same way (CBR, cyclic refresh, speed 7),
  while FFmpeg's libvpx-vp9 (VBR, speed 8, no AQ) loses none. Left open.
- **F1, the stale blocks: libvpx's `|| sse == var` removed (user's call).** A
  side session found the cause: the DC skip test in `model_rd_for_sb_y_large`
  (CBR, ≥32x32) passes when the whole block's residual sums to ~0, which two
  cells swapping black and white make true. The C oracle gives the same stale
  frames. The user chose to drop the shortcut over keeping libvpx's behaviour
  or switching to VBR. New `tools/fixes.py` holds the port's deliberate C
  changes: it writes the fixed copies the reference build compiles
  (`refharness/fixes/`, swapped in by CMakeLists.txt) and applies the same
  edits to the pruned tree before translation, so the port and oracle stay
  byte-exact with each other. The 43 existing scripts give the same 789
  packets as before (they never hit the shortcut); content kind 4 (cells)
  and script `enc-s7-cells` do, and the unfixed port failed it at packet 6.
  `StaleBlockTests`: 10 cell pairs swapping every 3 frames at 720p, 355 of
  900 pairs stale before, none after.
- **P1 — encode speed, branch `vp9-perf` (2026-11-29).** Aaron's ask: push
  the frame rate as far as it goes, threads within reason, client machines.
  - *Row based multithreading on threads.* `enc_row_mt_worker_hook` now
    gets its thread: the tiles' job queues are taken from by
    compare-and-swap (`worker_threads.job_queue_take`, where libvpx takes
    `job_mutex`), and `row_mt_sync_read`/`_write` wait on `cur_col`. Its
    output is the same on any number of threads above one, but not as on one
    (with row_mt and threads libvpx turns `adaptive_rd_thresh` off).
  - *The loop filter on every worker* (libvpx stops at the tile columns),
    waiting a superblock at a time, and *the bitstream packed while it
    runs*: `loopfilter_frame` leaves the filtering to `pack_bitstream`
    (`defer_loop_filter`), which packs on a helper thread with the tile
    workers and filters on the rest, when there are at least as many of
    those as the pack takes (8 threads at 1080p).
  - *SIMD*: the 4x4 and 8x8 DCTs, forward and inverse (`txfm_simd.cs`), the
    DC/V/H/TM intra predictors (`intrapred_simd.cs`), and SSSE3 `pmaddubsw`
    sub-pixel variances (AVX2 from 32 wide). Stream hashes are the same with
    SIMD on and off.
  - *`VP9Codec`*: I420 frames are encoded in place (the image header points
    at the caller's planes) rather than copied; threads by frame size (1, 2
    from 640x360, 4 from 720p, 8 from 1080p, 16 from 1440p, no more than the
    processors), row_mt on with more than one, tile columns log2 of the
    threads (capped by the width).
  - *The oracle with threads.* vp9ref is CONFIG_MULTITHREAD 0, so its
    workers' jobs run in turn on the calling thread and the syncs don't
    wait. Its loop filter row workers then filter rows before the rows above
    them, so every threaded script drifted from the second inter frame:
    `REFERENCE_FIXES` in `fixes.py` (reference copies only) gives
    `loop_filter_rows_mt` one worker. Its `row_base_thresh_freq_fact` was
    never NULLed or freed (`#if CONFIG_MULTITHREAD`), which both sides now
    do (FIXES). Six `enc-rowmt-*` scripts (360p to 1080p, speeds 5 to 9,
    3x3 SVC, a resize) are the references the port's threads must give.
  - *A race found by `enc-rowmt-resize`.* The frame after the shrink came
    out one of two ways run to run (two outcomes only; frame 3 identical,
    frame 4 different from its first superblock; correct every time with the
    row jobs run in turn). Cause: libvpx's `find_predictors` skips
    `vp9_mv_pred` for a scaled reference, so `combined_motion_search` starts
    from a stale `mv_best_ref_index`, here whatever `cpi->td`'s MACROBLOCK
    (the last worker's, run by the calling thread) last left, which every
    worker's is copied from at the next frame. The oracle's first worker
    takes every row, so its `cpi->td` stays zero. Fix (both sides): reset it
    with `pred_mv_sad`. The oracle's threaded scripts didn't change;
    `enc-s7-resize` (one thread) changed from packet 7. `ThreadTests` now
    also checks row_mt on 3, 4 and 8 threads against 2. 50 scripts, 891
    packets; Release and Debug pass.
  - *Measured* (VP9Benchmarks, 1080p speed 7 at about 3 Mbit/s, best of
    several runs, which varied by up to a third on this desktop): encode
    48.7 → 42.0 ms on 1 thread, 16.4 → 13.7 on 4, 10.9 on 8 (92 fps), 9.9
    on 16; decode 9.7 ms on 1, 3.2 on 4. 720p 6.8 ms on 4 threads,
    2560x1440 14.7 ms on 16. Big Buck Bunny at 1080p and 8 Mbps (encbench):
    24 fps on 1 thread, about 78 on 4, 104 to 120 on 8, 115 on 20; the
    CLI's busy bench pattern 39, 56 and 64.
  - *What didn't help*: longer spins before a sync sleeps (5 or 50 µs saved
    nothing and cost CPU). Above 8 threads at 1080p the CPU per frame rises
    steeply for little more speed (all-core clocks and hyperthreads).

## 1. Goal

A pure managed VP9 decoder and realtime encoder in `src/SIPSorcery.VP9`,
ported from libvpx, built the same way as the in-tree managed codecs:

- **Like SIPSorcery.H264 (`h264.net`) and SIPSorcery.VP8 (`vp8.net`):** a
  file-for-file port that keeps upstream's names, so the C# reads side by side
  with the C, checked bit-exact against a C-only build of the same libvpx
  commit.
- **A small modern facade on top:** `VP9Codec : IVideoEncoder` (encode and
  decode, bitrate, key frame interval, forced key frames), usable by
  SIPSorcery's existing `Vp9Packetiser`/`Vp9Depacketiser` and the examples.

No native binaries and no P/Invoke at runtime.

## 2. Source baseline

- libvpx `main` at `d1186e5b1` ("Remove simple encode", 28 Mar 2025), checked
  out at `C:\dev\libvpx`. BSD-3-Clause, © The WebM project authors, plus the
  additional IP rights grant in `PATENTS` (royalty-free VP9 patent licence from
  Google). Record the commit in every ported file's header.
- The port configuration (the `#if` values the C# is translated under):
  `CONFIG_VP9_HIGHBITDEPTH=0`, `CONFIG_REALTIME_ONLY=1`,
  `CONFIG_VP9_TEMPORAL_DENOISING=0`, `CONFIG_VP9_POSTPROC=0`,
  `CONFIG_INTERNAL_STATS=0`, `CONFIG_MULTITHREAD=0`, `CONFIG_RATE_CTRL=0`,
  `CONFIG_NON_GREEDY_MV=0`, no SIMD (`HAVE_*=0`), no runtime CPU detection.
  A small pruning tool (`refharness/tools/prune.py`, a unifdef for these
  macros) produces the C the port actually translates: about 66k lines across
  `vp9/`, `vpx_dsp/`, `vpx_scale/`, `vpx_mem/`, `vpx/` and `vpx_ports/`,
  headers and comments included. Without `CONFIG_REALTIME_ONLY` the encoder
  alone would be 58k lines; realtime-only drops two-pass, the temporal filter,
  alt-ref AQ, TPL use, the inter RD search and the good/best speed features.

| Module | Pruned lines (C + headers) |
|---|---|
| `vp9/common` (minus postproc/mfqe/debugmodes) | ~10k |
| `vp9/decoder` + `vp9_dx_iface.c` | ~5.5k |
| `vp9/encoder` (realtime only) + `vp9_cx_iface.c` | ~33k |
| `vpx_dsp` (C paths) | ~9k |
| `vpx_scale`, `vpx_mem`, `vpx/`, `vpx_ports` | ~5k |

## 3. Scope

### Decoder: everything 8-bit

- **Profiles 0 and 1** (8-bit 4:2:0, 4:2:2, 4:4:0, 4:4:4), every coding tool:
  all block and transform sizes, compound prediction, switchable filters,
  segmentation, tiles, lossless (WHT), intra-only frames, reference scaling
  (spatial SVC and resize), `show_existing_frame`, frame context handling,
  error resilience, and libvpx's corrupt-frame handling.
- **Single-threaded** as translated (`CONFIG_MULTITHREAD 0`). Threads came
  later (T1): tile columns and the loop filter's rows on worker threads, the
  same frames as one thread.
- **Out of scope:** high bit depth (profiles 2/3, which the C build also
  rejects with `CONFIG_VP9_HIGHBITDEPTH=0`), postproc and MFQE.

### Encoder: libvpx's realtime-only build

- Exactly what libvpx compiles with `--enable-realtime-only`: one pass,
  `VPX_DL_REALTIME`, speeds 5–9 (realtime-only clamps lower speeds to 5),
  the non-RD pick mode, variance-based partitioning, CBR/VBR/CQ/Q rate
  control, cyclic-refresh AQ (mode 3, what libwebrtc uses), the noise
  estimator, skin detection, internal resize, tiles, error resilience,
  temporal and spatial SVC through `svc_layercontext`, and the encoder API of
  `vp9_cx_iface.c` with the controls libwebrtc sets.
- **Single-threaded** as translated (`g_threads` > 1 was accepted, as
  upstream, but ran one thread). Threads came later (T1): tile columns, their
  bitstream writes and the loop filter's rows on worker threads, the same
  packets as one thread; row-mt's jobs still run on one thread.
- **Out of scope:** the temporal denoiser (`CONFIG_VP9_TEMPORAL_DENOISING`
  is off in the reference build too), high bit depth, two-pass and good/best
  quality (not in a realtime-only build).

## 4. Project layout and porting rules

```
src/SIPSorcery.VP9/
  SIPSorcery.VP9.csproj     net8.0;net9.0;net10.0, AllowUnsafeBlocks, LangVersion 12,
                            IsTrimmable, IsAotCompatible
  README.md, LIBVPX_LICENSE, LIBVPX_PATENTS
  VP9Codec.cs               IVideoEncoder facade (encode + decode)
  vpx/ vpx_mem/ vpx_ports/  API types, allocation, helpers
  vpx_dsp/ vpx_scale/       one .cs per C file
  common/ decoder/ encoder/ one .cs per vp9/<dir>/*.c (header contents with it)
  vp9_dx_iface.cs, vp9_cx_iface.cs, vp9_iface_common.cs
test/SIPSorcery.VP9.UnitTest/      kernel fixtures against the C build
test/SIPSorcery.VP9.TestVectors/   decoder MD5 over the stream corpus, encoder byte match
thirdparty/libvpx-vp9-dotnet-port/ refharness (C-only CMake builds + drivers), reference/
                                   (generated tables), this diary
```

Porting rules (mostly H.264's, which worked):

1. **File for file, name for name.** `vp9/decoder/vp9_decodeframe.c` becomes
   `decoder/vp9_decodeframe.cs`, a `static unsafe partial class
   vp9_decodeframe`. Functions keep their C names. Every file's class is
   imported with `global using static`, so call sites read as in C; a C
   `static` function stays `private` to its class, which reproduces C's file
   scope (two files can both have a private `set_offsets`).
2. **Types from headers** live with the `.c` file that owns the header (or in
   the header's own `.cs` when there is no `.c`), as `unsafe struct`s with
   C field names and fixed buffers. Multi-dimensional arrays are flattened
   fixed buffers with the C dimensions as constants and small accessors.
   Struct value copies (`cm->fc = cm->frame_contexts[i]`) stay value copies.
3. **Memory: unsafe pointers into native memory.** `vpx_malloc`/`vpx_calloc`/
   `vpx_memalign`/`vpx_free` are ported over `NativeMemory`, with a counter
   so tests check that every decoder/encoder frees what it allocated. Big
   context structs (`VP9Decoder`, `VP9_COMP`) live in native memory and are
   passed by pointer as in C.
4. **rtcd tables:** `vp9_rtcd.h`, `vpx_dsp_rtcd.h`, `vpx_scale_rtcd.h` become
   static `delegate*` fields initialised to the `_c` kernels, so call sites
   stay `vpx_idct4x4_16_add(...)` and SIMD can be slotted in later behind a
   test that it equals C.
5. **Errors:** `vpx_internal_error` (longjmp) throws a `VpxInternalError`
   exception carrying the `vpx_codec_err_t`; the `setjmp` sites catch it.
6. **Macros** become `[MethodImpl(AggressiveInlining)]` helpers or consts.
   Keep C integer widths, promotions and wrap-around. Keep `double` vs `int`
   exactly as in the C (rate control is mostly `double`); .NET on Windows
   uses the same CRT `pow`/`exp`/`log` as MSVC.
7. **Not ported:** SIMD/assembly folders, `CONFIG_*` branches that are off in
   the port configuration, threads (kept as single-thread code paths),
   the command-line tools.
8. **File headers:** SIPSorcery header block ("Port of: …", libvpx commit,
   the attribution line *Claude Opus 5.5 (Anthropic AI assistant, model:
   claude-opus-5-5), commissioned by Aaron Clauson*, BSD-3), then the libvpx
   copyright notice.

## 5. Verification

1. **Reference builds (P0.1).** CMake + MSVC builds of `C:\dev\libvpx` with a
   hand-written C-only `vpx_config.h` and rtcd headers generated by upstream's
   `rtcd.pl`:
   - `vpxrt`: the port configuration (realtime only). The oracle for the
     encoder and the decoder, linked into the `vp9ref` driver.
   - `vpxfull`: the same but `CONFIG_REALTIME_ONLY=0`, linked into the
     `vp9corpus` driver, which uses the good-quality, two-pass and alt-ref
     encoder to make decoder test streams with the tools the realtime
     encoder never uses (compound prediction, alt-ref, all transform sizes).
2. **Shared synthetic content.** A small integer content generator (moving
   gradients, shapes and seeded noise) written once in C and once in C#, so
   encoder tests need no YUV files.
3. **Kernel fixtures.** `vp9ref kernels` runs every ported kernel on seeded
   random and edge-case inputs and writes `reference/kernels.tsv`; the unit
   tests replay it. Kernels first, because a wrong kernel is cheap to find
   alone and expensive to find inside a stream.
4. **Decoder corpus.** `vp9corpus` writes IVF streams (profiles 0 and 1,
   odd sizes, tiles, lossless, SVC, resize, error resilient, frame-parallel
   mode, intra-only, show-existing frames) into the TestVectors project, and
   `vp9ref decode` records per-frame MD5s of the C decoder's output. The C#
   decoder must match every frame. A header dump tags each stream with the
   tools it actually uses, so coverage is measured, not assumed.
5. **Encoder streams.** `vp9ref encode` runs scripted configurations (speed,
   rate control mode, bitrate, AQ, tiles, resize, key frame requests,
   bitrate changes, temporal/spatial layers) through the vpx encoder API on
   the shared content and records the hash of every output packet plus the
   reconstruction. The C# encoder, driven through its ported API with the same
   script, must produce identical bytes.
6. **Round trip and interop.** Encoder output decodes with the C# decoder,
   FFmpeg's VP9 decoder and Chromium (the desktop app's browser pane) through
   the examples.

## 6. Steps

- **P0.1** Reference harness: the two C-only CMake builds, generated rtcd
  headers, `vp9ref` and `vp9corpus`, the content generator.
- **P0.2** Skeleton: csproj, GlobalUsings, `vpx_mem`, `vpx_ports`
  (mem_ops, msvc helpers), `vpx_integer`, error handling, both test projects,
  slnx and slnf entries.
- **C1** `vpx_dsp` decoder kernels and `vpx_scale`: `inv_txfm`, `intrapred`,
  `loopfilter`, `vpx_convolve` (incl. scaled), `bitreader`,
  `bitreader_buffer`, `prob`, `yv12config`, `yv12extend`, the rtcd tables.
  Acceptance: kernel fixtures.
- **C2** `vp9/common`: enums and tables, entropy (coef/mode/mv), scan, quant,
  seg, tile, blockd, filter, scale, mvref, pred, reconinter, reconintra, idct,
  loopfilter, alloccommon, frame buffers. Acceptance: kernel fixtures for the
  reconstruction pieces.
- **D1** Decoder: `vp9_decodeframe`, `vp9_decodemv`, `vp9_detokenize`,
  `vp9_dsubexp`, `vp9_decoder`, `vp9_dx_iface`, `vpx_decoder`/`vpx_codec`/
  `vpx_image`. Acceptance: every corpus frame's MD5 matches the C decoder.
- **D2** `VP9Codec` decode: from `Vp9Depacketiser` frames to I420/BGR.
- **E1** `vpx_dsp` encoder kernels: `fwd_txfm`, `quantize`, `sad`,
  `variance`, `avg`, `subtract`, `sum_squares`, `bitwriter`,
  `skin_detection`; `vp9_dct`, `vp9_quantize`. Acceptance: kernel fixtures.
- **E2** Encoder entropy coding: `vp9_cost`, `vp9_treewriter`, `vp9_subexp`,
  `vp9_encodemv`, `vp9_tokenize`, `vp9_bitstream`, `vp9_segmentation`.
- **E3** Encoder core: `vp9_encoder`, `vp9_encodeframe`, `vp9_pickmode`,
  `vp9_mcomp`, `vp9_encodemb`, `vp9_rdopt` (the realtime half), `vp9_rd`,
  `vp9_ratectrl`, `vp9_speed_features`, `vp9_aq_cyclicrefresh`,
  `vp9_noise_estimate`, `vp9_skin_detection`, `vp9_svc_layercontext`,
  `vp9_picklpf`, `vp9_context_tree`, `vp9_extend`, `vp9_lookahead`,
  `vp9_frame_scale`, `vp9_resize`, and whatever of `vp9_ethread`/`tpl`/
  `ext_ratectrl` a single-threaded realtime encode reaches.
- **E4** `vp9_cx_iface` and `vpx_encoder`; `VP9Codec` encode. Acceptance:
  every scripted configuration matches the C encoder byte for byte.
- **I1** Wire-up: README, an example, and the codec in the places `vp8.net`
  is offered (check each before adding).
- **Later:** SIMD kernels behind the rtcd tables (done for most kernels, S1),
  threads (T1), high bit depth.

## 7. SIPSorcery integration

- `VP9Codec : IVideoEncoder, IDisposable` encodes I420/BGR/RGB `RawImage`s to
  VP9 frames for `Vp9Packetiser` (one superframe per encode) and decodes the
  frames `Vp9Depacketiser` produces.
- SDP: VP9 profile-id 0 (the default).
- VP9 is royalty-free (libvpx's `PATENTS` grant), so unlike SIPSorcery.H264
  the package can be packable; keep `IsPackable` as SIPSorcery.VP8 has it and
  leave publishing to Aaron.

## 8. Risks

1. **Size.** ~66k lines of pruned C is more than OpenH264. The kernel-first
   order and the corpus keep each step checkable on its own.
2. **Float determinism in rate control.** Keep `double` operation order. If a
   mismatch traces to a CRT math function, record it here.
3. **Upstream drift.** Pin `d1186e5b1`.
4. **Speed.** A straight C-path port is several times slower than libvpx with
   SIMD; the rtcd tables leave room for SIMD later.
