# SIPSorcery.VP8

[![NuGet](https://img.shields.io/nuget/v/SIPSorcery.VP8.svg)](https://www.nuget.org/packages/SIPSorcery.VP8)
[![NuGet downloads](https://img.shields.io/nuget/dt/SIPSorcery.VP8.svg)](https://www.nuget.org/packages/SIPSorcery.VP8)

A **pure C# VP8 video codec** for the
[SIPSorcery](https://www.nuget.org/packages/SIPSorcery) real-time
communications library. No native binaries, no PInvoke -- runs anywhere
.NET runs.

It is a port of the WebM project's
[libvpx](https://chromium.googlesource.com/webm/libvpx) (v1.14.0, commit
`d1186e5b1`): its VP8 decoder and its realtime encoder, the one browsers use
for WebRTC. Use this package when you want VP8 video without the FFmpeg native
dependency required by
[SIPSorceryMedia.FFmpeg](https://www.nuget.org/packages/SIPSorceryMedia.FFmpeg).

libvpx is BSD licensed and comes with Google's patent grant, reproduced here in
`LIBVPX_LICENSE` and `LIBVPX_PATENTS`.

## Status

**The decoder and the realtime encoder work, byte for byte as libvpx does.** The
port is checked against a C-only build of the same libvpx commit (see
[`thirdparty/libvpx-vp8-dotnet-port`](https://github.com/sipsorcery-org/sipsorcery/tree/master/thirdparty/libvpx-vp8-dotnet-port)).

| Path | State |
|---|---|
| **Decoder** | Every frame of the 61 libvpx test vectors decodes to the C decoder's MD5, and so do the same streams with bytes damaged and frames cut short. |
| **Encoder** (libvpx's realtime one-pass mode) | Every packet of 67 scripted encodes on one thread, and of 56 on 2, 4 and 8 threads, matches the C encoder's bytes: rate control and fixed quantisers, odd sizes, key frame requests, bitrate and size changes, temporal layers and error resilience among them. |
| **Browsers** | Chrome, Edge and Firefox decode its video and it decodes theirs ([test/browser](https://github.com/sipsorcery-org/sipsorcery/tree/master/test/browser)). |

Not ported: libvpx's good-quality and two-pass encoding, the denoiser, the
postprocessor, error concealment and its own SIMD code (the port has C# SIMD
kernels of its own).

## Installation

```bash
dotnet add package SIPSorcery
dotnet add package SIPSorcery.VP8
```

## Quickstart -- send a VP8 test pattern over WebRTC

```csharp
using SIPSorcery.Media;
using SIPSorcery.Net;
using Vpx.Net;

var pc = new RTCPeerConnection(null);

// VP8Codec implements IVideoEncoder, which both encodes and decodes.
var vp8Codec = new VP8Codec();
var testPatternSource = new VideoTestPatternSource(vp8Codec);

var track = new MediaStreamTrack(testPatternSource.GetVideoSourceFormats(),
                                 MediaStreamStatusEnum.SendOnly);
pc.addTrack(track);

testPatternSource.OnVideoSourceEncodedSample += pc.SendVideo;
pc.OnVideoFormatsNegotiated += formats =>
    testPatternSource.SetVideoSourceFormat(formats.First());

// The browser asks for a key frame when it joins or loses one.
pc.OnKeyFrameRequested += _ => vp8Codec.ForceKeyFrame();

await testPatternSource.StartVideo();
```

## Encoding

`EncodeVideo` takes I420, NV12, BGRA, RGBA, BGR and RGB frames of any size up to
16383x16383, and returns one VP8 frame each. It is set up as libwebrtc sets up
libvpx: realtime one-pass CBR with no frame dropping. A new frame size starts a
new stream with a key frame.

| Property | Default | Purpose |
|---|---|---|
| `TargetBitrateKbps` | 0 | The bitrate to aim for. 0 picks 0.1 bits a pixel at 30 fps: 921 kbit/s at 640x480, 2764 at 1280x720, 6220 at 1920x1080. Can change at any time. |
| `BaseQIndex` | -1 | -1 leaves quality to the rate control. 0 (best) to 127 fixes the quantiser and ignores the bitrate. |
| `KeyframeIntervalFrames` | 30 | The most frames from one key frame to the next. 1 makes every frame a key frame. |
| `Speed` | 6 | 1 (best quality) to 16 (fastest): libvpx's realtime `cpu-used`. |
| `Threads` | 0 | Encoder threads. 0 picks 1 below 720p, 2 from it, 4 from 1080p and 8 from 1440p, no more than the processors. More threads cost a little quality. |
| `FrameRate` | 0 | The rate the bitrate is shared over. 0 times frames by when they arrive. Set it when encoding faster or slower than real time, from a file say. |

`ForceKeyFrame` makes the next frame a key frame. `Vp8NetVideoEncoderEndPoint`
is the same encoder and decoder as a SIPSorcery video source and sink.

## Decoding

`DecodeVideo` returns I420, RGB or BGR, and BGR for any other format asked for.
`DecodeVideoFaster` returns the same in a buffer the codec re-uses. After a frame
that doesn't decode, `KeyFrameRequired` is true until a key frame does: ask the
sender for one with `pc.RequestKeyFrame()`.

Asking for I420 saves the conversion, which adds about a third to the decoding time.

## Upgrading from 11.0.1 and earlier

Those versions had a hand-ported decoder and a much simpler encoder. Changes to
know about:

- **The encoder aims for a bitrate** instead of using a fixed quantiser of 32. Set
  `BaseQIndex` for a fixed quantiser. For the same picture it needs about a tenth
  of the bits.
- **`DecodeVideo` returns the pixel format it's asked for.** It used to return BGR
  whatever was asked for.
- **`EnableIntraFallback` does nothing** and is obsolete: intra prediction is always
  considered.
- **The codec's internals are no longer public** (`frame_encoder`, `mb_encoder`,
  `vpx_decoder`, `vp8_dx`, `StrHelper` and so on). `VP8Codec` and
  `Vp8NetVideoEncoderEndPoint` are the API.
- Older versions decode the new encoder's streams, but not at odd sizes (321x241):
  they never supported those.

## Examples

The repository includes two end-to-end demos that use this package:

- **[WebRTCGetStarted](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/WebRTCExamples/WebRTCGetStarted)**
  -- the main repo getting-started demo. Pure C# WebRTC server
  streaming an animated test pattern + audio to a browser, using
  SIPSorcery.VP8 as the video encoder. (Originally
  WebRTCGetStartedVP8Net; promoted to be the canonical getting-started
  example now that the pure C# VP8 path is the default for in-tree
  WebRTC video.)
- **[WebRTCClientCodecs](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/WebRTCExamples/WebRTCClientCodecs)**
  -- WebRTC client receiving a browser's video and decoding it locally,
  with vp8.net as the managed VP8 decoder. (Originally
  WebRTCClientVP8Net.)

## Speed

Milliseconds a frame on an i9-10900 with .NET 10, for 60 frames of a film clip at
the default bitrate, best of three passes, on a desktop in use.

| | 640x480 | 1280x720 | 1920x1088 |
|---|---|---|---|
| Encode, 1 thread | 3.1 | 8.8 | 19.3 |
| Encode, 2 threads | 1.9 | 7.3 | 16.0 |
| Encode, 4 threads | 1.8 | 4.7 | 10.0 |
| Encode, 8 threads | 1.5 | 3.3 | 7.3 |
| Decode to I420 | 0.8 | 2.4 | 5.5 |
| Decode to BGR | 1.1 | 3.5 | 8.1 |
| *11.0.1, encode* | *9.5* | *28.0* | *64.6* |
| *11.0.1, decode to BGR* | *not measured* | *20.4* | *41.7* |

The hot kernels have SIMD forms (C# `Vector128`: SSE2 on x64 and AdvSimd on
Arm64, with SSSE3 and AVX2 where they help) that give exactly what the C kernels
give. The `SIPSorcery.VP8.DisableSimd` `AppContext` switch turns them off. The first
few frames are slower while the JIT compiles the codec.

[`benchmarks/SIPSorcery.VP8`](https://github.com/sipsorcery-org/sipsorcery/tree/master/benchmarks/SIPSorcery.VP8)
measures it on generated frames.

## Related packages

- **[SIPSorcery](https://www.nuget.org/packages/SIPSorcery)** -- the
  main real-time communications library.
- **[SIPSorceryMedia.Abstractions](https://www.nuget.org/packages/SIPSorceryMedia.Abstractions)**
  -- the `IVideoEncoder` interface this package implements.
- **[SIPSorceryMedia.FFmpeg](https://www.nuget.org/packages/SIPSorceryMedia.FFmpeg)**
  -- alternative VP8 implementation via native FFmpeg (faster, but
  pulls in native dependencies and an LGPL licence).

## License

BSD 3-Clause License. See [LICENSE](https://github.com/sipsorcery-org/sipsorcery/blob/master/LICENSE.md) at the
repo root.
