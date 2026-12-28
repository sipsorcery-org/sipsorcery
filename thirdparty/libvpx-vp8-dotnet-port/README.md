# libvpx VP8 → C# port (SIPSorcery.VP8)

Tooling and records for porting the VP8 codec of
[libvpx](https://chromium.googlesource.com/webm/libvpx) to managed C# in
[`src/Codecs/SIPSorcery.VP8`](../../src/Codecs/SIPSorcery.VP8). It shares its
translation tools with the [VP9 port](../libvpx-vp9-dotnet-port/README.md),
whose README explains them; the plan is [`docs/vp8-rewrite.md`](../../docs/vp8-rewrite.md).

- **Pinned upstream:** `d1186e5b1` (v1.14.0), BSD-3-Clause with Google's
  patent grant. The tools expect a checkout at `C:\dev\libvpx`.
- **Scope:** the decoder and the realtime one-pass encoder
  (`CONFIG_REALTIME_ONLY=1`), without the denoiser, postprocessing, error
  concealment or multi-resolution encoding, translated from the C kernels.

## Reference harness (`refharness/`)

A CMake build of the pinned libvpx with no SIMD and no assembly, the bit-exact
oracle. `vp8ref` uses `config/rt` (no threads) and `vp8refmt` `config/mt`.

```
cmake -S refharness -B refharness/build -G "Visual Studio 17 2022" -A x64 [-DLIBVPX_DIR=C:/dev/libvpx]
cmake --build refharness/build --config Release
refharness/build/Release/vp8ref decode ../../test/SIPSorcery.VP8.TestVectors/TestVectors reference/decode.tsv
refharness/build/Release/vp8ref damage ../../test/SIPSorcery.VP8.TestVectors/TestVectors reference/damage.tsv
refharness/build/Release/vp8ref encode refharness/scripts/encode.txt reference/encode.tsv [ivfdir]
refharness/build/Release/vp8refmt encode refharness/scripts/encode-mt.txt reference/encode-mt.tsv
refharness/build/Release/vp8ref kernels reference/kernels.tsv
```

`enctime <in.yuv> "<script line>"` and `dectime <in.ivf>` time the C.

- `encode.txt` scripts must use a **negative `cpu`** (a fixed speed). At 0 or
  above, libvpx picks its speed from how long each frame took, so the packets
  depend on the machine. That logic was compared once, with both sides given
  the same made-up frame time (0, 3, 9, 14, 25, 32 and 60 ms; 4 scripts of 30
  frames): every packet matched.
- MSBuild does not notice changes to sources under the temp folder. When
  building an edited copy of libvpx there, pass `--clean-first`.

- `encode-mt.txt` has the threaded encodes. The packets depend on the number of threads, not on their
  timing, so they can be compared like the others.

## Threads

The encoder's row threads (`ethreading.c`) are translated, with `CONFIG_MULTITHREAD` on for the encoder's
files alone. `src/Codecs/SIPSorcery.VP8/vpx_ports/threading.cs`, written by hand, supplies the C's threads,
semaphores and atomics. The decoder's threads are not ported: libvpx uses them only for streams with
several token partitions.

## Regenerating the port

```
python refharness/tools/regen_vp8.py C:/dev/libvpx ../../src/Codecs/SIPSorcery.VP8 <work dir>
```

Fixes go into the tools, never the generated files: `port_vp8.py` says which
libvpx files make which class, `patches_vp8.py` holds the VP8-specific fixes and
`HAND_OWNED` the generated-looking files that are kept by hand. After a change
to a shared tool, regenerate the VP9 port too and check it gives no diff.
