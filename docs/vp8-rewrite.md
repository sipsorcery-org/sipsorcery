# VP8 rewrite – plan

> **Done on 28 December 2026**, all steps. [Section 7](#7-results) has the results. The rest is the plan as
> it was before the work, so "now" in it means before the rewrite.

How to make the managed VP8 codec (`SIPSorcery.VP8`, `VP8Codec`) fast enough and good enough for real
use, encoder and decoder. Written on 28 December 2026 from master at `95a5571c7`, and extended to the
decoder the same day. Numbers marked *estimate* have not been measured; everything else was run or read.

## Summary

- **Replace both with a port of libvpx's, made with the VP9 port's tools.** They already turned
  libvpx's VP9 into byte-exact C#. Tried on VP8 with only the configuration changed, they translated
  all but two of the 58 C files needed; those two look like one translator bug. None of it has been
  compiled yet.
- **The encoder's problem is bitrate more than speed.** It needs about **9 to 10 times libvpx's
  bitrate** for the same picture, because it has almost none of a VP8 encoder's tools. It isn't a port
  of libvpx's encoder: it's a foundation written for this repo in April 2026 (PRs #1562 to #1591).
- **The decoder's problems are speed and wrong pictures.** It is a port, by hand, from 2020. It takes
  42 ms a 1080p frame, and gets **20 of the repo's 61 test vectors wrong**. Three small mistakes
  explain them all ([1.5](#15-the-decoders-wrong-pictures)).
- **Fix those three first**, in the decoder we ship today. They don't need the rewrite.
- **What we get:** motion search, all the intra modes, the loop filter, golden frames, rate control,
  any frame size, temporal layers and threads in the encoder; a correct, SIMD decoder.
- **Target:** encode 1080p at 30 fps on 4 threads and decode it in 10 ms on one, byte for byte the
  same as the C.

## 1. Where things are now

### 1.1 The encoder, measured

i9-10900, .NET 10, one thread, 60 frames of Big Buck Bunny as 30 fps I420, one key frame then P
frames, best of three passes after warm-up. libvpx is FFmpeg's (native SIMD), real-time, CBR,
`cpu-used -6`, one thread; its times include FFmpeg's start-up. PSNR is luma.

| Size | Encoder | ms a frame | Bitrate | PSNR | libvpx's bitrate for that PSNR |
|---|---|---|---|---|---|
| 640x480 | vp8.net, Q32 (default) | 9.5 | 9.6 Mbit/s | 35.9 dB | 1.1 Mbit/s (**9.0x**) |
| | libvpx | 2.6 | 1.1 Mbit/s | 36.1 dB | |
| 1280x720 | vp8.net, Q32 | 28.0 | 28.8 Mbit/s | 36.6 dB | 3.1 Mbit/s (**9.3x**) |
| | vp8.net, Q60 | 24.2 | 13.3 Mbit/s | 33.1 dB | under 1.4 Mbit/s (**over 9.5x**) |
| | libvpx | 7.5 | 2.8 Mbit/s | 36.1 dB | |
| 1920x1088 | vp8.net, Q32 | 64.6 (15 fps) | 64.0 Mbit/s | 37.2 dB | 6.1 Mbit/s (**10.5x**) |
| | libvpx | 16.2 | 5.5 Mbit/s | 36.6 dB | |
| | libvpx, 4 threads | 6.6 | 5.5 Mbit/s | 36.1 dB | |

(The last column is interpolated between libvpx's measured points.)

- `EnableIntraFallback` makes P frames 63 to 87% slower and changes the bitrate by 2% or less.
- **P frames can be worse than key frames.** At 1080p, Q32, all key frames took 53.4 Mbit/s at
  37.7 dB; P frames took 64.0 Mbit/s at 37.2 dB. Without motion vectors, predicting from the same
  place in the last frame is often worse than not predicting.
- One clip, with movement in it. A still scene would look much better for the current encoder.

### 1.2 What the encoder is missing

| Tool | libvpx real-time | `frame_encoder.cs`, `mb_encoder.cs` |
|---|---|---|
| Intra modes | 4 luma, 4 chroma, 10 for 4x4 blocks | DC only |
| Inter modes | zero, nearest, near, new and split vectors, sub-pixel | zero vector only |
| References | last, golden, alt-ref | last |
| Coefficient probabilities | updated per frame | always the defaults |
| Loop filter | yes | off (level 0) |
| Rate control | CBR, with buffer model and frame dropping | none: fixed `BaseQIndex` |
| Frame sizes | any | multiples of 16; 1920x1080 throws |
| Threads, token partitions | yes | one |

### 1.3 Where the encoder's time goes

720p, Q32, sampled:

| Share | Where |
|---|---|
| 30% | `EncodeMacroblockZeroMvLast` and what's inlined in it (subtract, copies, inverse Walsh) |
| 22% | `vp8_pack_tokens` |
| 12% | `EncodeInterFrameInto` (copying macroblocks in and out) |
| 14% | the inverse DCT and its wrapper |
| 5%, 4%, 2% | tokenising, forward DCT, quantising |

No single hot spot. The cost is the design: each macroblock is copied into `byte[]`s, each block
into its own `short[]`, and tokens go into 25 `List<TOKENEXTRA>` a macroblock, each token holding a
reference to a probability array. Nothing is SIMD.

### 1.4 The decoder, measured

libvpx's streams from 1.1 (one token partition), 60 frames, one thread. vp8.net's times are
`DecodeVideo`'s, conversion to BGR included; libvpx's are FFmpeg's without conversion but with its
start-up.

| Size | vp8.net | libvpx |
|---|---|---|
| 1280x720 | 20.4 ms | 2.2 ms |
| 1920x1088 | 41.7 ms (24 fps) | 4.6 ms |

At 720p, about 31% of the samples are in the six-tap filter, 20% in `decode_mb_rows`, 15% in
`DecodeVideo` itself (copying the planes out; the BGR conversion is another 3%), and roughly 13% in
the loop filter's kernels. All of it is scalar.

Other limits: odd sizes throw (175x143 decodes, but `VP8Codec` can't convert it), the pixel format
asked for is ignored (always BGR), `DecodeVideoFaster` isn't implemented, and nothing tells the caller
to ask for a key frame after a loss, as `VP9Codec.KeyFrameRequired` does.

### 1.5 The decoder's wrong pictures

Every vector in `test/SIPSorcery.VP8.TestVectors` was decoded with vp8.net and with libvpx, and the
I420 output compared by MD5: **41 match, 20 don't**. On the ones looked at frame by frame, libvpx and
FFmpeg's own VP8 decoder agree with each other, and ours drifts: in 007 and 011 to 12 dB within about
20 frames. The tests don't see it, as there is one, it decodes one vector, and it checks only that a
picture comes out.

| Where | Mistake | Effect |
|---|---|---|
| `vp8_loopfilter.cs:176` | Each segment's filter levels are written 4 bytes after the last one's; the table has 16 a segment | Wrong loop filter with segmentation on |
| `decodeframe.cs:764` | The restore after a frame with `refresh_entropy_probs` 0 is backwards: it saves `fc` over `lfc` | Next frames read with the wrong probabilities |
| `onyxc_int.cs`, `FRAME_CONTEXT.CopyOf` | `mvc` is copied by reference, so the saved motion vector probabilities change with the current ones | The same |

With all three fixed, every vector matches. (`segmentation-1425` and `-1436` change size part way, so
FFmpeg needs `-noautoscale` for the comparison.)

libvpx's own encoder clears `refresh_entropy_probs` in its error resilient mode, so this isn't only a
matter of test streams. Whether today's browsers send such streams hasn't been checked.

## 2. The choices

For the encoder:

| | Speed | Bitrate | Work | Verdict |
|---|---|---|---|---|
| **A. Tune it** (SIMD, flat buffers, threads) | perhaps 3x faster (*estimate*) | still 9 to 10x | Small | Fixes the wrong thing |
| **B. Add the tools by hand** | falls as each is added | improves with each | Large: it's writing libvpx's `pickinter`, `mcomp`, `ratectrl` again, with nothing to check decisions against | No |
| **C. Port libvpx's encoder with the VP9 tools** | see 2.2 | libvpx's | Medium: tools, tests and method exist | **Yes** |

A would be thrown away by C, so it's not worth doing first.

For the decoder, tuning the 2020 port would work, since its structure is libvpx's. Generating it is
still better: `vp8/common` is generated for the encoder anyway, `vp8/decoder` adds seven files, and it
rules out a fourth hand-porting mistake.

### 2.1 Why C is realistic

- **The tools exist.** `thirdparty/libvpx-vp9-dotnet-port/refharness/tools` prunes, translates and
  fixes up libvpx's C. VP8 is in the same checkout (`C:\dev\libvpx`, `d1186e5b1`), in the same style.
- **Tried it.** With VP8 on in the configuration, 50 of the 51 files of `vp8/common`, `vp8/encoder`
  and `vp8_cx_iface.c` translated, about 25,600 lines with headers, and 6 of the 7 decoder files (the
  eighth, `threading.c`, also failed, but threads are written by hand). `findnearmv.c` and
  `decodemv.c` crash the translator with the same error (`pop from empty list`). Its only TODOs in
  the encoder and common files were `#if`s on macros the pruning table doesn't know yet. The
  compile-and-fix pass hasn't been run, and is where surprises would be.
- **It's checkable.** A C-only build of the same source is the oracle: same input, same bytes.
- **Much of the SIMD exists.** VP8 uses the same `vpx_dsp` SAD, variance and subtract kernels as
  VP9. New: the six-tap and bilinear filters, 4x4 DCT and Walsh, the quantisers, the loop filter.

### 2.2 What speed to expect

*Estimate.* For encoding, the VP9 port's C kernels took 315 ms a 1080p frame; SIMD made it 42 ms, and 4 threads
13.7 ms. Native VP8 takes 16 ms. At 1.5 to 2 times native, the port would take **25 to 35 ms on one
thread and 10 to 14 ms on four**. For decoding, 1.5 to 2 times native is
7 to 9 ms a 1080p frame, before converting to BGR; the VP9 port's decoder takes 9.7 ms. Steps 4 and 5
replace these with measurements.

## 3. Design

- **Own namespace, side by side.** Generated code goes in `src/Codecs/SIPSorcery.VP8/`, internal, in
  `SIPSorcery.VP8`, with pointers and native memory as in VP9. The encoder and decoder share its
  `common`. The existing code in `Vpx.Net` stays beside it until step 8.
- **The package and `VP8Codec` stay.** Same class, same `IVideoEncoder`, same end point.
- **Configuration.** Real-time only, `CONFIG_MULTITHREAD` handled as in VP9 (left out of the
  translation, threads written by hand). `cpu-used` negative, which fixes the speed; positive values
  choose it from the clock, and couldn't be tested byte for byte.
- **Threads.** libvpx gives each thread every nth macroblock row, waiting on the row above. Rows are
  assigned by number, so the output for a thread count should be repeatable. It isn't the
  one-thread output (0.5 dB lower at 1080p above), so the oracle needs a threaded build too.
- **Decoder threads** are left out at first. libvpx only uses them for streams with several token
  partitions. Add them if one thread misses the target.
- **Damaged streams.** The decoder takes whatever the network brings. libvpx's error concealment is
  off by default and stays out; damaged and cut-off frames are part of the decoder's tests.
- **Shared code is generated again, not referenced.** `SIPSorcery.VP9`'s kernels are internal to
  another package. Generating them into both keeps the packages separate; the source is the tools.
- **Tools move somewhere shared.** They have VP9 names and paths built in (`port.py`, `patches.py`,
  the namespace in `c2cs.py`). Make the codec a parameter; VP9 must regenerate with no diff.

### 3.1 Public API

| Now | After |
|---|---|
| no bitrate | `TargetBitrateKbps`, changeable while running, as in `VP9Codec` |
| `BaseQIndex` | Kept. Setting it means a fixed quantiser, no rate control |
| `KeyframeIntervalFrames`, `ForceKeyFrame`, `FramesSinceLastKeyframe` | Kept |
| `EnableIntraFallback` | Kept, obsolete, does nothing: libvpx always considers intra |
| – | `Threads` (0 = by frame size), `Speed` |
| `DecodeVideo` always gives BGR | Gives I420, RGB or BGR as asked, BGR for anything else, as `VP9Codec` |
| `DecodeVideoFaster` throws | Implemented |
| – | `KeyFrameRequired` |
| odd sizes throw | Any size, both ways |
| public `frame_encoder`, `mb_encoder`, `vpx_decoder`, `vp8_dx`, ... (146 types in all, with the ones that stay) | Gone, with the old code ([section 6](#6-decisions)) |

This also gives [send-side congestion control](send-side-congestion-control.md) a real rate
controller to drive in place of its planned `BaseQIndex` rule, and
[simulcast](simulcast-send.md) its smaller layers without the multiple-of-16 limit.

## 4. Steps

One PR each. The decoder goes before the encoder: it's smaller, it proves `common`, and then it checks
the encoder's output. `VP8Codec` doesn't change until step 6, except for the fixes in step 0.

| Step | What | Done when |
|---|---|---|
| **0. Fix today's decoder** | The three mistakes in 1.5. A test that compares every vector's frames with libvpx's MD5s. | All vectors match |
| **1. Harness** | Make the tools take a codec, and fix the `findnearmv` and `decodemv` crash. C-only VP8 build; `vp8ref` with decode, encode, damaged-stream and kernel modes. `VP8Benchmarks`, with the numbers of 1.1 and 1.4. | VP9 regenerates with no diff; reference hashes written |
| **2. Decoder matches** | Translate `vp8/common`, `vp8/decoder`, `vp8_dx_iface`. C kernels, one thread, internal. | Every frame of every vector, and of the damaged ones, equals the C's |
| **3. Encoder matches** | Translate `vp8/encoder`, `vp8_cx_iface`. C kernels, one thread, internal. | Every packet of every script equals the C's: odd sizes, CBR, fixed Q, forced key frames, bitrate and size changes, temporal layers, error resilient. Step 2's decoder gives the encoder's own reconstruction |
| **4. SIMD** | Shared and decoder kernels first: six-tap, bilinear, inverse DCT and Walsh, loop filter. Then the encoder's: VP9's SAD, variance and subtract, then the DCT, Walsh and quantisers. | Each kernel equals its C version on random and edge input; steps 2 and 3 still match; **1080p decode measured against 10 ms** |
| **5. Encoder threads** | Row threads, with the loop filter beside the encode. | 2, 4 and 8 threads equal the threaded C; **1080p30 on 4 threads measured** |
| **6. Switch decoding over** | New decoder behind `VP8Codec` and the end point, with the API of 3.1. | Existing tests pass, or their change is explained in the PR; Chromium and Firefox streams decode, with packet loss too |
| **7. Switch encoding over** | New encoder behind `VP8Codec` and the end point. New golden hashes. | As above; the 2020 decoder (as fixed in step 0), FFmpeg, Chromium and Firefox all decode it |
| **8. Remove the old code** | Delete it and its unit tests; fix the README, which describes the old codec. | `Vpx.Net` has only `VP8Codec`, the end point and what they expose |

**Go/no-go after step 2.** It tests the approach on the smaller half. If it doesn't work out, nothing
users see has changed. Step 8 is apart from 6 and 7 so that a release can ship with the old code still
there to go back to.

## 5. Risks

- **The compile-and-fix pass** is untested on VP8. VP9 needed generic translator fixes there.
- **The first frame's quality and size change for everyone** at step 7: rate control replaces a
  fixed quantiser. It's a release note, and possibly a major version.
- **The pixel format change** in step 6 reaches callers who pass something other than BGR and rely on
  getting BGR anyway. Check the ones in this repo; put it in the release notes.
- **Old receivers.** Released versions keep the decoder mistakes of 1.5. Our encoder shouldn't use
  segmentation or `refresh_entropy_probs` 0 by default, or they'll show wrong pictures.
- **`thirdparty/libvpx` and `C:\dev\libvpx`** are two copies. The port should use the pinned
  checkout only, as VP9 does.

## 6. Decisions

Made by Aaron on 28 December 2026:

1. **Default bitrate** scales with the frame size: about 0.1 bits a pixel at 30 fps, so 0.9 Mbit/s at
   480p, 2.8 at 720p, 6.2 at 1080p.
2. **The public internals of the encoder** (`frame_encoder`, `mb_encoder` and so on) are removed, a
   breaking change on NuGet. This plan takes the same to hold for the decoder's (`vpx_decoder`,
   `vp8_dx` and so on): nothing in `src`, `examples` or `benchmarks` outside the package uses them.
3. **The default key frame interval** stays at 30 for the switch, and can be raised later.
4. **The decoder** is in scope.

## 7. Results

Same clip, machine and method as 1.1 and 1.4, through `VP8Codec`, which now includes its colour conversion
and copying. libvpx is native.

| 1920x1088 | Before | After | libvpx |
|---|---|---|---|
| Encode, 1 thread | 64.6 ms | 19.3 ms | 16.2 ms |
| Encode, 4 threads (the default) | – | 10.0 ms | 6.6 ms |
| Bitrate and PSNR, 1 thread | 64.0 Mbit/s, 37.2 dB | 5.7 Mbit/s, 36.5 dB | 5.5 Mbit/s, 36.6 dB |
| Decode to I420 | – | 5.5 ms | 4.6 ms |
| Decode to BGR | 41.7 ms | 8.1 ms | – |

- **Both targets are met**: 1080p at 30 fps on 4 threads (100 fps), and 10 ms a decoded frame on one (5.5).
- **BGR conversion** is `PixelConverter`'s, in SIPSorceryMedia.Abstractions. It took 9 ms a frame, longer than
  the decoding, until PR 2199 gave it SIMD forms; with those, decoding to BGR went from 14.6 ms to 8.1.
- **Exactness**: every comparison in step 2, 3 and 5 matches, with the C kernels and with SIMD.
- **Old receivers** (section 5): master's decoder, with the mistakes of 1.5 still in it, and the one fixed in
  step 0 decode 11 of the new encoder's streams to the same bytes as the new decoder. They throw on a 12th,
  321x241, as odd sizes never worked in them.
- **Browsers**: Chrome, Edge and Firefox decode it and it decodes them (`Vp8CodecTests` in test/browser).
- **Linux** (x64, WSL): 12 streams encode and decode to the same bytes as on Windows.
- **Not checked**: packet loss on a live connection, Safari, macOS and Arm64.
- Differences from the plan: `ethreading.c` was translated after all, with the threading primitives
  written by hand. Steps 6 to 8 were made together, on one branch.
