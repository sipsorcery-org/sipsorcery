# SIPSorcery.VP9 porting conventions

The rules every ported file follows. They make the translation mechanical, so
the C# can be read line by line against the pruned C (the C after
`refharness/tools/prune.py` has resolved the port configuration's `#if`s).

## Files, classes, names

- One `.cs` per C file, in the same directory shape: `vp9/common/vp9_scan.c` ->
  `src/Codecs/SIPSorcery.VP9/common/vp9_scan.cs`, `vpx_dsp/inv_txfm.c` ->
  `vpx_dsp/inv_txfm.cs`, `vp9/vp9_dx_iface.c` -> `vp9_dx_iface.cs`.
- Everything is in `namespace SIPSorcery.VP9;` (file-scoped).
- Each file's functions are in `internal static unsafe partial class <file base
  name>` (e.g. `vp9_scan`, `inv_txfm`). A header's contents (types, inline
  functions, constants) go into the class of the `.c` with the same base name;
  a header with no `.c` gets its own `.cs` and class (`vp9_onyxc_int`,
  `vpx_dsp_common`, `vp9_enums`, ...).
- `GlobalUsings.cs` has `global using static SIPSorcery.VP9.<class>;` for every
  class, so call sites read exactly as in C. **Add the using for each new
  class.**
- C functions keep their names. A C `static` (file scope) function is
  `private static`; anything declared in a header is `internal static`.
  `static INLINE` header functions get
  `[MethodImpl(MethodImplOptions.AggressiveInlining)]`.
- Every file starts with the SIPSorcery header block (see any existing file:
  "Port of:", the libvpx commit `d1186e5b1`, the attribution line, BSD-3), then
  the libvpx notice:

  ```
  /*
   *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
   *
   *  Use of this source code is governed by a BSD-style license
   *  that can be found in the LICENSE file in the root of the source
   *  tree. An additional intellectual property rights grant can be found
   *  in the file PATENTS.  All contributing project authors may
   *  be found in the AUTHORS file in the root of the source tree.
   */
  ```
  (use the year of the upstream file's notice).

## Types

- Integer typedefs are global aliases (`uint8_t`, `int16_t`, ..., `size_t =
  nuint`, `ptrdiff_t = nint`, `intptr_t = nint`, `tran_low_t = short`,
  `tran_high_t = int`, `vpx_prob = byte`, `BD_VALUE = nuint`). C `long` /
  `unsigned long` are 32-bit on the MSVC reference: use `int` / `uint`.
- **C enums and `#define` constants become `const int` members** of the owning
  header's class, and the enum's type name becomes a global alias of the
  type's C storage (`int` for a C `enum`; libvpx's `typedef uint8_t BLOCK_SIZE`
  etc. alias `byte`). So `BLOCK_SIZE bs = BLOCK_8X8;` and
  `num_8x8_blocks_wide_lookup[bsize]` work as in C. Casts are needed where C
  narrows silently (`(BLOCK_SIZE)(bsize - 1)`).
- Structs are `internal unsafe struct` with the C field names and order.
  - 1-D primitive arrays: `public fixed byte name[N];`
  - Arrays of structs and multi-dimensional arrays: the generic inline arrays
    in `vpx_ports/inline_arrays.cs` (`A2<T>` .. `A64<T>` etc., add lengths as
    needed), nested: `uint8_t x[4][6][3]` -> `A4<A6<A3<byte>>> x;` so
    `s->x[a][b][c]` reads as in C. Address of an element: `&s->x[a][b][0]`.
  - Unions: `[StructLayout(LayoutKind.Explicit)]` with `[FieldOffset]`.
  - Function pointers: `delegate*<...>` fields; aliases for the C typedefs in
    `GlobalUsings.cs`.
  - Value copies (`cm->fc = cm->frame_contexts[i]`) stay value copies.
- Big context structs (`VP9_COMMON`, `VP9Decoder`, `VP9_COMP`, `MACROBLOCKD`)
  live in native memory (`vpx_calloc`) and are passed by pointer, as in C.
- Static const tables: native-memory pointers built once by `Tab`
  (`vpx_ports/tab.cs`): `internal static readonly uint8_t* foo = Tab.U8(...)`,
  multi-dimensional as pointers to inline arrays
  (`Tab.Make<A4<A2<byte>>>(flat...)`), so they index and pass as pointers like C.

## Semantics to keep

- Integer widths, promotions and wrap-around exactly as C (the project is
  unchecked). Two classic traps:
  - **signed/unsigned mixes**: C converts `int` to `unsigned` in `int <
    unsigned` comparisons and arithmetic; C# widens both to `long`. Cast
    explicitly to reproduce C: `(uint)x < y`.
  - C narrows on assignment silently; C# needs a cast: reproduce the C
    truncation with an explicit `(short)`, `(byte)` cast, never a clamp.
- `double` vs `float` vs `int` arithmetic exactly as C, same operation order.
  C's `(int)double` truncates like C#'s.
- `assert` -> `Debug.Assert`. `memcpy`/`memset`/`memmove` -> the helpers in
  `vpx_ports/crt.cs` (same names). `abs` -> `abs` (crt.cs).
- `DECLARE_ALIGNED(n, T, name[N])` locals -> `T* name = stackalloc T[N];`
  (never `stackalloc` inside a loop: hoist it).
- `vpx_malloc`/`vpx_calloc`/`vpx_memalign`/`vpx_free` are in
  `vpx_mem/vpx_mem.cs` (native memory, counted for leak tests).
- `vpx_internal_error(info, code, msg)` throws `VpxInternalErrorException`
  when `info->setjmp` is set (C's longjmp) and returns otherwise (as C). A
  `setjmp(info->jmp)` site becomes `try { ... } catch
  (VpxInternalErrorException) { <the setjmp branch> }`.
- `va_list` control arguments are passed as `nint` (an int value or a
  pointer): `va_arg(args, int)` -> `(int)arg`, `va_arg(args, T*)` -> `(T*)arg`.
- rtcd entries (`vpx_dsp_rtcd.h`, `vp9_rtcd.h`, `vpx_scale_rtcd.h`) are static
  methods in `vpx_dsp_rtcd` / `vp9_rtcd` / `vpx_scale_rtcd` that forward to
  the `_c` kernel (AggressiveInlining). Code that stores an rtcd function in a
  table takes its address: `&vpx_sad16x16`.
- Single-threaded: `CONFIG_MULTITHREAD=0`, so `vpx_thread`'s workers run
  synchronously (port the non-threaded implementation).
- Do not port anything under the port configuration's disabled `#if`s
  (high bit depth, postproc, internal stats, denoiser, non-realtime encoder).
