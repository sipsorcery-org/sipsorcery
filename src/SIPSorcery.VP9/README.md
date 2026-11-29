# SIPSorcery.VP9

A **pure C# VP9 video codec** for the
[SIPSorcery](https://www.nuget.org/packages/SIPSorcery) real-time
communications library, ported from the WebM project's
[libvpx](https://chromium.googlesource.com/webm/libvpx) (v1.14.0, commit
`d1186e5b1`). No native binaries, no PInvoke.

VP9 is royalty free: libvpx is BSD licensed and comes with Google's patent
grant, reproduced here in `LIBVPX_LICENSE` and `LIBVPX_PATENTS`.

## Status

**The decoder and the realtime encoder work, byte for byte as libvpx does,
apart from one deliberate change to the encoder (see Changes from libvpx).**
The port is checked against a C-only build of the same libvpx commit with the
same configuration and the same change (see
[`thirdparty/libvpx-vp9-dotnet-port`](https://github.com/sipsorcery-org/sipsorcery/tree/master/thirdparty/libvpx-vp9-dotnet-port)).

| Path | State |
|---|---|
| **Decoder** (profiles 0 and 1, 8-bit) | Done. All 49 corpus streams (651 frames) decode to the C decoder's MD5 on every frame: libvpx's good-quality, best, two-pass, alt-ref and realtime encoders, 4:2:0, 4:2:2, 4:4:0 and 4:4:4, lossless, odd sizes down to 1x1, tiles, resizing, error resilient and frame parallel modes, temporal and spatial layers; the same on 4 threads. Chromium's live VP9 decodes. |
| **Encoder** (libvpx's realtime one-pass mode) | Done. Every packet of 44 scripted encodes (813 packets) matches the C encoder's bytes: speeds 5 to 9, CBR, VBR, CQ and fixed Q, cyclic refresh and no AQ, screen content, key frame requests and intervals, bitrate and size changes, dynamic resize, frame dropping, error resilience, tiles, lossless, profile 1 (4:2:2, 4:4:0, 4:4:4), 2 and 3 temporal layers and 2 or 3 spatial layers, runs of 60 to 120 frames at up to 1280x720, and flat cells swapping black and white. Every packet decodes with the ported decoder. On 2, 3 or 4 threads it writes the packets it does on one. Chromium decodes its stream live. |
| **Kernels** | The 7032 kernel fixtures (transforms, intra predictors, loop filters, convolutions, quantisers, SAD and variance, averages and hadamards) match the C kernels' outputs, and each SIMD kernel matches its C kernel on random and edge-case inputs. |

Not ported, because the realtime configuration leaves them out: libvpx's
good-quality and two-pass encoding, the alt-ref and temporal filters, high bit
depth (10 and 12 bit) and the postprocessor. libvpx's own SIMD code
(intrinsics and assembly) isn't ported either: the port has C# SIMD kernels of
its own (see Speed).

## Changes from libvpx

One line of libvpx's encoder is left out, on purpose. In CBR, its realtime
mode decision for blocks of 32x32 and up (`model_rd_for_sb_y_large` in
`vp9_pickmode.c`) takes a transform block's DC as zero when it's under the
quantiser's threshold, or when the residual over the whole block sums to
nearly nothing (`|| sse == var`). When two flat areas of one block change by
equal and opposite amounts, as a barcode's cells do when one turns white and
the other black, the sum cancels: the block is coded as skipped and keeps the
previous frame's pixels. Chromium's VP9 encoder does the same. The port tests
each transform block's DC alone, so those blocks are coded, at the same
bitrate and speed. The change is made in the C (the port's `tools/fixes.py`),
and the reference build the tests compare against has it too. Every other
encoder script gives the same bytes as upstream libvpx.

## Using the decoder

`VP9NetVideoEndPoint` is a SIPSorcery video sink. Give it the frames an
`RTCPeerConnection` assembles and it raises BGR pictures:

```csharp
var videoSink = new VP9NetVideoEndPoint();
videoSink.OnVideoSinkDecodedSample += (bgr, width, height, stride, format) => { /* display */ };

var pc = new RTCPeerConnection();
pc.addTrack(new MediaStreamTrack(videoSink.GetVideoSinkFormats(), MediaStreamStatusEnum.RecvOnly));
pc.OnVideoFrameReceived += videoSink.GotVideoFrame;
pc.OnVideoFormatsNegotiated += formats => videoSink.SetVideoSinkFormat(formats.First());
```

Handle `OnKeyFrameRequired` by sending the sender an RTCP PLI. The sink raises
it when a frame doesn't decode, which is what happens when it joins a stream
after its key frame or a frame was lost: libvpx then refuses frames until the
next key frame, and browsers send one only when asked. The
[`WebRTCClientCodecs`](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/WebRTCExamples/WebRTCClientCodecs)
example does all of this when its page picks vp9.net.

`VP9Codec` is the `IVideoEncoder` underneath, for decoding without an
endpoint. `DecodeVideo` takes one VP9 frame (a superframe, for layered
streams) and returns the picture it shows as I420, BGR or RGB.
`DecodeVideoFaster` returns the same in a buffer the codec re-uses. Profile 1
streams have their chroma point sampled down to 4:2:0.

## Using the encoder

`VP9Codec` is also the encoder, so it can go into any SIPSorcery video source
that takes an `IVideoEncoder`:

```csharp
var vp9Codec = new VP9Codec(targetBitrateKbps: 1000);
var testPattern = new VideoTestPatternSource(vp9Codec);

var pc = new RTCPeerConnection();
pc.addTrack(new MediaStreamTrack(testPattern.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly));
testPattern.OnVideoSourceEncodedSample += pc.SendVideo;
pc.OnVideoFormatsNegotiated += formats => testPattern.SetVideoSourceFormat(formats.First());
```

It encodes I420, BGRA, RGBA, BGR and RGB frames to one VP9 frame each, set up
as libwebrtc sets up libvpx for a single layer: realtime one-pass CBR, cyclic
refresh AQ, no frame dropping, profile 0. The constructor takes the target
bitrate, the speed (libvpx's `cpu-used`, 5 to 9, 7 by default as libwebrtc
uses for most sizes), the most frames between key frames and the threads
(see Speed).
`TargetBitrateKbps` can change at any time. A new frame size starts a new
stream with a key frame. SIPSorcery passes no timestamps, so frames are timed
by when they arrive, and the rate control follows the source's real frame rate.

SIPSorcery doesn't answer a receiver's key frame request on its own: call
`ForceKeyFrame` when `RTCPeerConnection.OnReceiveReport` brings an RTCP PLI or
FIR. The
[`WebRTCGetStartedCodecs`](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/WebRTCExamples/WebRTCGetStartedCodecs)
example does this when VP9 from vp9.net is picked on its page.

The underlying libvpx API is ported too (`vpx_codec_enc_init_ver`,
`vpx_codec_encode`, every realtime control including the SVC ones,
`vpx_codec_decode`, ...), internal for now: the tests drive it directly.

## Speed

The hot kernels have SIMD forms (`simd/`, C# `Vector128`: SSE2 on x64,
AdvSimd on Arm64): the convolutions, SAD, variance, the quantisers, the loop
filters and the encoder's averages and hadamards. They give exactly what the C
kernels give; the transforms and intra predictors are still C. The
`SIPSorcery.VP9.DisableSimd` `AppContext` switch turns them off. And what
libvpx's worker threads do without taking a lock runs on threads: the
encoder's tile columns and their bitstream writes, the decoder's tile columns
and the loop filter's superblock rows.

1080p at speed 7 on an i9-10900: camera-like frames (a textured background
panning at a sub-pixel rate, a block crossing it and sensor noise) at about
3 Mbit/s, encoded with a tile column per thread and decoded from a stream
encoded the same way
([`benchmarks/SIPSorcery.VP9`](../../benchmarks/SIPSorcery.VP9)):

| A frame | C kernels, 1 thread | SIMD, 1 thread | 2 threads | 4 threads |
|---|---|---|---|---|
| Encode | 312 ms | 48.7 ms | 28.0 ms | 16.4 ms (61 fps) |
| Decode | 58.7 ms | 9.7 ms | 5.4 ms | 3.1 ms |

Threads work on tile columns, which are at least 256 pixels wide: up to 4 at
720p and 1080p, 2 at 640x360. `VP9Codec` gives the encoder a thread per tile
column, choosing as libwebrtc does unless told (4 from 1280x720 with more than
4 processors, 2 from 640x360 with more than 2, else 1), and the decoder up to
4, as many as a stream has tile columns. libvpx's other way of threading the
encoder, row based multithreading (which libwebrtc turns on), runs its jobs on
the calling thread here, so `VP9Codec` leaves it off. The first few frames are
slow (up to a few hundred ms each) while the JIT compiles the encoder.

Live, in [`TranscodeLoop`](../../benchmarks/TranscodeLoop) with a browser's
1080p30 VP9 test card in and out, `VP9Codec` decodes a frame in 13 to 14 ms
(to BGR) and encodes one in 18 to 20 ms (p95 under 23 ms) on 4 threads, so it
keeps up. With the change above, page B reads the test card's strip in every
frame, and 40 s runs at 1080p (VP8 or VP9 in) and a 30 s run at 720p pass
(encode p50 14.8 ms at 1080p, 9.7 ms at 720p). Before it, page B couldn't
read tens to hundreds of frames a run, as with Chromium's own libvpx encoder
set up the same way.

## Port conventions

- **File for file.** Each `.cs` file ports one libvpx source file (and its
  header) and keeps its name, and the ported code keeps libvpx's function and
  type names, so it can be read side by side with the C.
- **Generated, then patched.** The C is pruned to the port's configuration and
  translated by the tools in
  [`thirdparty/libvpx-vp9-dotnet-port/refharness/tools`](https://github.com/sipsorcery-org/sipsorcery/tree/master/thirdparty/libvpx-vp9-dotnet-port/refharness/tools);
  every fix is made in the tools, so the whole port regenerates from the C.
  Only `VP9Codec`, `VP9NetVideoEndPoint` and the files under `vpx_ports` that
  stand in for the C runtime are written by hand.
- **Native memory.** Codec state is unmanaged structs in native memory
  (`vpx_mem`), reached through pointers as upstream does, so the GC never
  moves or scans it. Dispose `VP9Codec` to free it.
- **C semantics.** Integer promotion, wrapping arithmetic and `double`
  operation order follow the C exactly, which is what keeps the encoder's
  rate control and mode decisions byte-exact.

## Tests

- `test/SIPSorcery.VP9.UnitTest`: the kernel fixtures, and the SIMD kernels
  against the C kernels.
- `test/SIPSorcery.VP9.TestVectors`: the decoder corpus, the encoder scripts
  (byte-exact and decodable, with leak checks), threads against one thread,
  `VP9Codec`'s encode and decode surface, and blocks whose changes cancel
  (`StaleBlockTests`).

```
dotnet test SIPSorcery.VP9.slnf -c Release
```

They pass in Debug too (about 4.5 minutes rather than 40 s), where libvpx's own
`assert`s are live as `Debug.Assert`s, along with the bounds checks on the
inline arrays.

## License

The port is BSD 3-Clause, as SIPSorcery is. The ported code is also covered
by libvpx's BSD 3-Clause `LICENSE` and its `PATENTS` grant, in
`LIBVPX_LICENSE` and `LIBVPX_PATENTS`.
