# Video pipeline benchmarks

[`run-video-bench.ps1`](run-video-bench.ps1) measures the SIPSorcery video pipeline across resolution
presets: the **maximum frame rate of each encoder and decoder alone**, and of a **real WebRTC
session** sending, receiving, or both. It writes markdown tables (with the machine's CPU/memory) and
the raw JSON to `results/`.

It is meant to be run **locally** (not in CI): the numbers are machine specific, so treat the output
as a snapshot of that machine, not an absolute spec.

## How it works

Two CLI commands do the measuring, each for what it is built for:

- **`webrtc video-bench`** times one component alone, in-process, with no network, as fast as it
  will go. It gives the codec columns.
- **`webrtc loopback`** runs a real WebRTC session in one process: it publishes a generated test
  pattern to an in-process WHIP receiver (the same `LibraryVideoPublisher` as `webrtc whip`) and
  receives it back. It gives the WebRTC pipeline table.

The encode and decode tables (`video-bench`):

- **Encode** (`video-bench --encoder <e> --codec <c> --bitrate <preset bitrate>`): the encoder runs
  flat out on a moving test pattern and the reported `achievedFps` is its maximum rate (RTP
  packetisation included). Measured for the managed `vp8.net`, `av1.net`, `h264.net` and `vp9.net`
  encoders and the `ffmpeg` encoder on **H264, VP8, VP9, H265 and AV1**. `h264.net` and `vp9.net` are
  measured on the threads they pick for the frame size. `h264.net`
  codes a slice a thread, and picks 1 up to 640x480, 2 above that, 3 above 1280x960, and 4 (OpenH264's
  most) from 1920x1080 on more than 8 processors; that's the table libwebrtc has for OpenH264 and
  leaves off by default, for one thread. Its frame skipping is off so that it encodes every frame, as
  the other encoders do. `vp9.net` codes a tile column a thread, and picks 2 from 640x360 and 4 from
  1280x720, as libwebrtc does for libvpx VP9, and 8 for frames wide enough for 8 tile columns (1440p
  and up) on more than 8 processors, where libwebrtc stops at 4.
  - Every encoder's result counts the frames that gave no output (`framesWithoutOutput`). A rate
    control that skips frames makes an encoder look faster than it is, since a skipped frame costs
    almost nothing, so a run where more than 5% of the frames give no output is reported as n/a.
- **Decode** (`video-bench --decoder <d> --encoder <clip encoder> --codec <c>`): a two-second clip is
  encoded once, untimed, then the decoder alone decodes it in a loop flat out. The reported
  `achievedFps` is its maximum rate.
  - **Decode H264 / VP8 / VP9 / H265 / AV1 (ffmpeg)**: the SIPSorcery FFmpeg decoder, on clips from
    the FFmpeg encoder. AV1 clips use a resolution based tile layout (1 tile up to 720p, 2×2 at
    1080p, 4×4 at 4K) so the decoder can use more than one core, as it would with a browser's stream.
  - **Decode VP8 (vp8.net)**: the managed Vpx.Net VP8 decoder, on the same FFmpeg VP8 clip (libvpx) as
    the FFmpeg decoder.
  - **Decode H264 (h264.net)**: the managed SIPSorcery.H264 decoder, on the same FFmpeg H264 clip
    (libx264 Constrained Baseline) as the FFmpeg decoder, so the two are compared on one stream.
  - **Decode VP9 (vp9.net)**: the managed SIPSorcery.VP9 decoder, on the same FFmpeg VP9 clip
    (libvpx-vp9) as the FFmpeg decoder.
  - **Decode AV1 (av1.net)**: the managed SIPSorcery.AV1 decoder, on the same FFmpeg AV1 clip
    (SVT-AV1) as the FFmpeg decoder, whose AV1 decoder is dav1d. It picks 1 thread up to 640x360, 2
    below 1280x720 and 4 from there.

`h264.net`, the managed OpenH264 port, is for educational use only (H.264 is covered by patents; see
its [README](../../Codecs/SIPSorcery.H264/README.md)) and is never packaged, so the published tool leaves it
out. The script builds the CLI from source with `-p:IncludeH264Net=true` to measure it, and
`-SkipH264Net` leaves it out.

`vp9.net`, the managed libvpx VP9 port, is in the published tool. `-SkipVp9Net` leaves its columns out.

The WebRTC pipeline table (`loopback`, ffmpeg encoder and decoder, H264 by default):

- **Transport (no codec)** (`--pre-encode 300 --max-rate`, no decode): pre-encoded frames replayed
  flat out and discarded on receipt. The pure transport ceiling (packetise → SRTP → socket →
  depacketise), the maximum everything else sits under.
- **Send (encode)** (`--max-rate`, no decode): live encode sent flat out, frames discarded on
  receipt. The most an app that only sends (a camera, a WHIP publisher, a bot) can publish.
- **Receive (decode)** (`--pre-encode 300 --decode --video null`): a pre-encoded stream decoded on
  receipt. The most an app that only receives (a viewer, a recorder) can decode.
- **Full call (encode + decode)** (`--decode --video null`): live encode, send, receive and decode in
  one process.

Receive and full call are found by searching `--fps`, not by sending flat out: WebRTC has no
backpressure, so a sender that outruns the decoder makes the receiver drop frames, which breaks the
reference chain and stops later frames decoding. A rate passes when the sender delivers it and no
more than 2% of the frames sent are lost, dropped or fail to decode; the search stops within 5% of
the maximum.

## Run it

```powershell
# FfmpegPath points at the directory holding the FFmpeg shared libraries (avcodec-*.dll, ...).
./run-video-bench.ps1 -FfmpegPath "C:\path\to\ffmpeg\bin"
```

Useful parameters (all optional):

| Parameter | Default | Notes |
| --- | --- | --- |
| `-Presets` | `480p 720p 1080p 1440p 4k` | Resolutions to test. |
| `-TargetFps` | `30` | The nominal rate the encoders run their rate control at. The measured rates are maximums either way. |
| `-PresetBitrate` | per-preset map | Realistic bitrate (bps) per preset for the encoders and the decode clips. |
| `-PipelineCodec` | `h264` | The codec the pipeline table sends with (ffmpeg encoder and decoder). `''` skips the table. |
| `-PipelinePreEncodeFrames` | `300` | Frames the transport and receive probes pre-encode and replay. |
| `-PipelineLossThreshold` | `0.02` | Largest fraction of sent frames the receive and full-call searches may lose and still pass. |
| `-PipelinePrecision` | `0.05` | The receive and full-call searches stop once the bounds are within this fraction. |
| `-DurationSeconds` | `6` | Seconds per run. |
| `-Runs` | `1` | Runs per point; the median is taken. Increase for less noise. |
| `-FfmpegPath` | (PATH) | FFmpeg shared-library directory. |
| `-OutputDir` | `./results` | Where `results.json` and `RESULTS.md` are written. |
| `-SkipH264Net` | off | Leaves out the `h264.net` columns and builds the CLI without SIPSorcery.H264, as it is published. |
| `-SkipVp9Net` | off | Leaves out the `vp9.net` columns. |
| `-Codecs` | (all) | Only these codecs' encode and decode columns (`vp8`, `vp9`, `h264`, `h265`, `av1`), to re-measure some of them. |

The CLI is published to a temp directory once at the start, then invoked per run, so build/JIT noise
is out of the measurement loop.

To measure one cell by hand, run the same command the script does, for example:

```powershell
dotnet run -c Release --project src/SIPSorcery.Cli -- webrtc video-bench --preset 1080p --decoder ffmpeg --codec av1 --json
```

The `h264.net` cells need the source build flag:

```powershell
dotnet run -c Release --property:IncludeH264Net=true --project src/SIPSorcery.Cli -- webrtc video-bench --preset 1080p --encoder h264.net --json
```

The `vp9.net` cells need no flag:

```powershell
dotnet run -c Release --project src/SIPSorcery.Cli -- webrtc video-bench --preset 1080p --encoder vp9.net --codec vp9 --json
```

## Output

`results/RESULTS.md` (the committable report: machine info and the capacity table) and
`results/results.json` (machine and raw results).

## Caveats

- **Codec columns are components alone.** A real call encodes, packetises, sends, receives and
  decodes on the same machine, so the rates these tables show are not achievable together. The
  pipeline table's full call column is what a whole stream manages.
- **Both ends of the loopback run on one machine.** Send also pays for depacketising and receive for
  replaying and encrypting. The transport column shows how small that cost is next to the codecs;
  a true one-way figure needs two machines.
- **Decode speed depends on the stream as well as the decoder.** The same decoder can run at very
  different rates on clips from different encoders, AV1 tiling especially.
- **`vp8.net` was rewritten after 11.0.1**, and is several times faster than the versions up to it.
  Its threads: 1 below 720p, 2 from it, 4 from 1080p and 8 from 1440p.
- **The managed encoders and FFmpeg's aren't doing the same work.** libx264 runs on every core
  with its own speed settings, and FFmpeg's libvpx-vp9 runs on every core with row multi-threading
  at cpu-used 8; `h264.net`, `vp8.net` and `vp9.net` follow libwebrtc's set-up of OpenH264 and libvpx
  apart from their thread counts (`vp9.net`: CBR, cpu-used 7, one thread a tile column, no row
  multi-threading). The managed columns
  compare the ports with each other and show the headroom over 30 fps, rather than measuring how far
  each is from its C original.
