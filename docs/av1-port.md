# AV1 port – plan

How to give SIPSorcery a managed AV1 decoder, and bring the encoder's source into this repo so that AV1
has no outside dependency. Written on 28 December 2026 from master at `fec9e42ee`. Numbers marked
*estimate* have not been measured; everything else was run or read.

**All the steps were done on 28 December 2026.** [Section 7](#7-how-it-came-out) has the results and
what changed on the way; the sections before it are the plan as it was written.

## Summary

- **Two pieces of work that don't depend on each other.** Bring in the encoder (one PR), and port the
  decoder (six steps).
- **Encoder: copy av1rt's source in, with our fix.** `SIPSorcery.AV1` uses the `Av1rt` 0.1.1 package,
  which still leaves [stale blocks on screen](https://github.com/BorgGames/av1rt/pull/1). It's already a
  line by line port of libaom, so there is no reason to redo it now.
- **Decoder: port libaom's, with the VP8 and VP9 tools.** Tried on the 66 C files involved, the tools
  translated 60 with only configuration changes, and 62 after one small one. Nothing has been
  compiled yet.
- **Speed is the main risk.** libaom's plain C takes 47 ms a 1080p frame, so the port needs SIMD to be
  usable at all. With it, 17 to 26 ms on one thread is likely (*estimate*).
- **Target:** decode 1080p in 25 ms on one thread and 10 ms on four, every frame byte for byte the same
  as the C.

## 1. Where things are now

### 1.1 What we have

| | |
|---|---|
| `SIPSorcery.AV1` | About 800 lines: `AV1VideoEncoder` (an `IVideoEncoder`) and colour conversion. .NET 10 and later only. Both decode methods throw. |
| `Av1rt` 0.1.1 | The encoder, from NuGet: libaom `d03d2c63a1`'s realtime encoder, 8-bit 4:2:0. About 118,000 lines, no unsafe code, SIMD with AVX2 only. BSD-2-Clause, with the Alliance for Open Media's patent licence. |
| RTP | `AV1Packetiser` and `AV1Depacketiser`, already in the main library. |
| Decoding | Only through FFmpeg. |

The fix for the stale blocks is on a branch in `C:\dev\av1rt`. The upstream PR has been open since
26 November, and the repository's last push was on 20 November.

### 1.2 How fast libaom decodes

i9-10900, 60 frames of Big Buck Bunny at 1080p, 8 Mbit/s at 60 fps, from av1rt's reference encodes. The
C build is the one av1rt is tested against. The others are FFmpeg's, start-up included.

| Decoder | 1 thread | 4 threads |
|---|---|---|
| libaom, C only | 46.6 ms (21 fps) | not measured |
| libaom, with SIMD | about 13 ms | 5.8 ms |
| dav1d, with assembly | about 5 ms | 1.7 ms |

At 4K the C takes 230 ms a frame, libaom with SIMD 62 ms and dav1d 24 ms, all on one thread.

## 2. The choices

### 2.1 The encoder

| | Work | Verdict |
|---|---|---|
| **A. Keep the package** | none | Our fix waits on someone else, and so would the next one |
| **B. Copy the source in** | Small | **Yes** |
| **C. Generate it again with our tools** | Large | Not now |

C would give one method for all the codecs, SIMD on Arm64 and older .NET targets. But it replaces
118,000 working lines to get there. [Section 6](#6-decisions-to-make) says when to look at it again.

### 2.2 The decoder

| | Work | Verdict |
|---|---|---|
| **A. Extend av1rt by hand**, in its safe style | Large. It has much of `av1/common`, but not restoration, warped motion or OBU parsing, and none of the decoder | No: hand translation, and SIMD on x64 only |
| **B. Port libaom's decoder with our tools** | Medium: tools, tests and method exist | **Yes** |
| **C. Port dav1d** | Very large. Its speed is in its assembly, which our tools can't read | No |

B means two copies of `av1/common`: av1rt's for the encoder and a generated one for the decoder. That's
the cost of not regenerating the encoder. They share nothing at run time, so it costs size, not
correctness.

### 2.3 What the trial showed

The VP9 port's tools, in a scratch folder, with AV1's configuration switches added:

- **Size:** 12,800 lines of decoder and 46,900 of `av1/common` once pruned. Over a quarter of the
  second is quantiser tables. The VP8 and VP9 ports went through the same way.
- **Six files failed at first.** libaom declares its small enums with a macro (`UENUM1BYTE`) the
  tools don't know. Spelling it out fixed `blockd.c` and `decodemv.c`.
- **Four still fail:** `av1_loopfilter.c`, `entropymv.c`, `reconintra.c` and `decodeframe.c`. They
  crash the translator, and I haven't found the causes. `decodeframe.c` is the largest file of the decoder.
- About 90 places are marked for attention, 64 of them one kind of function parameter.
- **`CONFIG_REALTIME_ONLY` takes nothing out of the decoder**, so it can stay as the encoder has it.

### 2.4 What speed to expect

*Estimate.* On the benchmark, our VP8 decoder takes 1.26 times as long as FFmpeg's at 1080p. libaom's
SIMD is wider (AVX2) and AV1 has more kernels, so assume 1.3 to 2 times: **17 to 26 ms on one thread**.
That is 1080p at 30 fps with little to spare on one thread, so threads are part of the plan, not an extra.

## 3. Design

- **Where it goes.** The encoder in `src/Codecs/SIPSorcery.AV1/Av1rt/`, with its `LICENSE` and
  `PATENTS`, and namespace unchanged. The decoder in `src/Codecs/SIPSorcery.AV1/`, internal, namespace
  `SIPSorcery.AV1`, with pointers and native memory as in VP8 and VP9.
- **Tools** in `thirdparty/libaom-av1-dotnet-port/`, set up as VP8's are: its own tables and patches,
  VP9's translator. VP8 and VP9 must regenerate with no diff.
- **One libaom commit for both halves**, `d03d2c63a1`. The only copy here is in another session's
  temp folder; it needs a permanent home at `C:\dev\aom`.
- **What it decodes:** 8-bit 4:2:0, which is what browsers send for ordinary video. All the coding
  tools are in, film grain, palettes and screen content included. **10-bit streams are refused** with a
  clear error. Large scale tiles are left out.
- **SIMD** is `Vector128`, as in VP8 and VP9, so Arm64 gets it too, with AVX2 where it pays.
- **Threads** are written by hand. libaom can split one tile by superblock rows, so this
  doesn't depend on the sender using tiles. The deblocking, CDEF and restoration filters
  split by rows as well.
- **Damaged streams.** Cut-off and altered frames must give an error, never a crash or a hang.
  `KeyFrameRequired` tells the caller to ask for a key frame, as in `VP9Codec`.

### 3.1 Public API

| Now | After |
|---|---|
| `DecodeVideo`, `DecodeVideoFaster` throw | They decode, to I420, RGB or BGR as asked, BGR for anything else |
| – | `KeyFrameRequired`, `DecoderThreads` (0 = by frame size) |
| `AV1VideoEncoder` | Kept, though it now decodes too |
| `Av1EncoderOptions` and the other `Av1rt` types | Same names and namespace, now in our assembly |
| CLI: decode with `ffmpeg` | `av1.net` as well |

An app that also references the `Av1rt` package directly will see each type twice, and must drop the
package.

## 4. Steps

One PR each. E and D0 can go in either order.

| Step | What | Done when |
|---|---|---|
| **E. Encoder in-tree** | av1rt's source with our fix, its licence files, and the tests worth keeping. Drop the package reference. | Same packets as the fixed C encoder; the existing AV1 tests pass; trimmed and AOT builds work |
| **D0. Harness** | libaom at `C:\dev\aom`. Teach the tools `UENUM1BYTE`, and fix the four crashes. A C-only reference decoder. Test streams made with libaom's own encoder, one or more for each coding tool. | All 66 files translate; VP8 and VP9 regenerate with no diff; reference hashes written |
| **D1. Decoder matches** | C kernels, one thread, internal. | Every frame of every stream equals the C's; damaged ones give the C's result; **speed measured against the C's 47 ms** |
| **D2. SIMD** | Profile first, then the kernels it shows: probably convolution, inverse transforms, deblocking, CDEF, intra prediction, restoration. | Each kernel equals its C version on random and edge input; D1 still matches; **1080p measured against 25 ms** |
| **D3. Threads** | Superblock rows, then the filters. | 2, 4 and 8 threads give the one-thread frames; **1080p on 4 threads measured against 10 ms** |
| **D4. Switch it on** | Behind `AV1VideoEncoder`, with the API of 3.1, and in the CLI, benchmark and README. | Chromium and Firefox streams decode, with packet loss and temporal layers too; our own encoder's output decodes |

**Go/no-go after D1.** The question there is the ratio to the C. If C# takes over 1.5 times as long
on the same kernels, 25 ms is out of reach and the target needs another look. Nothing users see changes
until D4.

## 5. Risks

- **Speed.** A 1080p call decodes and encodes on the same machine. If D3 misses, the decoder is
  still useful at 720p, which has fewer than half the pixels.
- **The compile-and-fix pass** hasn't been tried. AV1 leans on nested macros and function pointer
  tables more than VP9 does.
- **Rare tools are easy to miss.** Realtime encoders never use many of AV1's tools, so ordinary
  streams won't test them. Hence a stream per tool in D0. libaom's published test vectors would add
  to that; they are a download, so I'd ask first.
- **Package size.** The two copies of `av1/common` and the tables will make `SIPSorcery.AV1`
  the largest codec package. Not measured.
- **We become the encoder's maintainer.** Fixes upstream have to be carried over by hand.

## 6. Decisions to make

1. **Copy av1rt in, or wait for upstream?** *Suggested:* copy it in, and tell its author as a courtesy.
   The licence allows it as long as the notices stay.
2. **Which .NET versions?** The encoder needs .NET 10. *Suggested:* the same for the decoder at first.
   The tools can produce .NET 8 and Unity builds, as they do for VP9, if someone asks.
3. **10-bit?** *Suggested:* no. It nearly doubles the kernels to write.
4. **When to regenerate the encoder with our tools?** *Suggested:* after D4, and only if Arm64 speed or
   an older .NET is wanted. By then `av1/common` will exist in generated form, so it's much less work.

## 7. How it came out

| | Target | Result |
|---|---|---|
| Frames | Same as the C | Every frame of the 87 streams, on 1, 2, 4 and 8 threads |
| 1080p, one thread | 25 ms | 10.0 ms (realtime stream with tiles), 15.4 ms (good quality, one tile) |
| 1080p, four threads | 10 ms | 3.7 ms with tiles, 10.1 ms with one tile |
| Encoder | Same packets as the fixed C encoder | Yes |

i9-10900. On the C's kernels the C# takes 1.3 to 1.5 times as long as the C, inside the go/no-go; SIMD did
the rest. The benchmark (`webrtc video-bench`, to BGR) at 1080p gives 127 frames a second for av1.net
and 232 for FFmpeg's dav1d.

**One tile gains little past two threads**: 10.3 ms on two, 10.1 on eight. A tile's symbols are read in
order, on one thread. libaom's C stops in the same place (49.7 ms on one thread, 27.3 on two, 25.0 on eight).

### What changed from the plan

- **The encoder has an assembly of its own**, `SIPSorcery.AV1.Encoder`, inside the same package, not a
  folder of `SIPSorcery.AV1`. A project in this repo that uses `Av1EncoderOptions` references both.
- **Threads are libaom's, translated**, not written by hand; only the thread primitives are by hand.
- **More formats:** 4:2:2, 4:4:4 and monochrome decode too, and come out as 4:2:0.
- **Colour:** RGB is made with the matrix and range the stream signals, BT.601 if it signals none.
  Chrome sends a canvas as full range BT.709 and doesn't signal it in the AV1 stream.
- **`WebRTCClientCodecs`** decodes with av1.net as well.

### Checked with browsers

`test/browser/Av1CodecTests.cs`, on Chrome, Edge and Firefox: video both ways, recovery after lost
packets, and (Chrome and Edge) three temporal layers with the highest dropped. Whole streams from Chrome
and Firefox were also decoded with dav1d, and the frames were the same.

### Not done

- Safari has not been tried. (The Arm paths have now run on Arm hardware: the AV1 tests pass on CI's
  `ubuntu-24.04-arm` runner.)
- libaom's published test vectors were not used: they are a download.
- The package is not published: `nuget.yml` still leaves it out. It is 1.4 MB.
- av1rt's author has not been told.
