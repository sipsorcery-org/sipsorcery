# TranscodeLoop

A smoke and benchmark test of SIPSorcery's WebRTC plumbing and its video codecs, made to be
watched. A browser (WebView2) sends a test card to SIPSorcery, SIPSorcery decodes it, encodes it
again and sends it to a second browser page, and the three pictures are shown side by side:

```
 page A ── leg A ──► RTCPeerConnection A ─► decode ─► BGR ─► encode ─► RTCPeerConnection B ── leg B ──► page B
 (browser encodes)   (recvonly)             vp8.net          vp8.net   (sendonly)             (browser decodes)
                                            h264.net         av1.net
                                            vp9.net          h264.net
                                            ffmpeg           vp9.net
                                                             ffmpeg
```

An MJPEG hop can be put between SIPSorcery's decode and encode (see "The MJPEG hop" below).

The browser does what browsers do well (capture, encode, decode, show) and SIPSorcery does
everything between: ICE, DTLS/SRTP, RTP, RTCP feedback, depacketising, decoding, encoding and
packetising. The first version is deliberately a UI, not a headless test: dropped keyframes, a
picture that's frozen or smeared, colours that are off, or audio that stutters are things a person
spots that counters can hide.

## Running it

Windows only (WinForms and WebView2). From this folder:

```
dotnet run -c Release
```

and press **Start**. The managed codecs (vp8.net, av1.net, h264.net, vp9.net) need nothing else. The `ffmpeg` codec
implementations need the FFmpeg 8 shared libraries on the `PATH` (for example
`winget install Gyan.FFmpeg.Shared`); the pickers only offer what was found.

## Codecs

Every codec SIPSorcery can carry is in the pickers: VP8, VP9, H264, H265 and AV1. Each leg's offer
has just the one codec, so the browser has to use it. What does the work in SIPSorcery:

| | Decodes | Encodes |
|---|---|---|
| **vp8.net** (SIPSorcery.VP8, managed) | VP8 | VP8 |
| **av1.net** (SIPSorcery.AV1, managed port of libaom's realtime encoder) | | AV1 |
| **h264.net** (SIPSorcery.H264, managed port of OpenH264) | H264 (Constrained Baseline, as WebRTC sends) | H264 (Constrained Baseline) |
| **vp9.net** (SIPSorcery.VP9, managed port of libvpx's VP9 decoder and realtime encoder) | VP9 (profiles 0 and 1) | VP9 (profile 0) |
| **ffmpeg** (SIPSorceryMedia.FFmpeg) | VP8, VP9, H264, H265, AV1 (dav1d) | VP8 (libvpx), VP9 (libvpx-vp9), H264 (libx264), H265 (libx265), AV1 (SVT-AV1) |

The pickers name FFmpeg's own codec, as found in the FFmpeg build that's loaded.

The browser is the other limit. WebView2 sends and receives VP8, VP9, H264 and AV1, but not H265
over WebRTC: it's built without libwebrtc's H265 code (Chrome isn't), so it can't send H265, and
although it claims it can receive it, the first H265 packet crashes it (see "Found so far"). So
H265 out is greyed for WebView2; `--try-h265` offers it anyway, for a later WebView2 that may have
it. A codec that can't be used on a leg is shown in its picker, greyed, with the reason.

## The MJPEG hop

Browsers don't send or receive MJPEG over WebRTC, so it can't be leg A's or leg B's codec.
**MJPEG hop** (quality 50, 75 or 90) puts it between SIPSorcery's decoder and its encoder
instead. Each decoded frame is JPEG encoded and sent as RFC 2435 RTP from one SIPSorcery
`RTPSession` to another over 127.0.0.1. SIPSorcery's depacketiser puts it back together, it's JPEG
decoded, and only then is it encoded for page B:

```
decode ─► BGR ─► JPEG ─► RTPSession (sendonly) ── relay ──► RTPSession (recvonly) ─► JPEG ─► BGR ─► encode
```

- The JPEG codec is Windows' own (GDI+), so the hop needs nothing installed. Its JPEGs are
  baseline, 4:2:0, with the standard Huffman tables: what RFC 2435 can carry.
- RFC 2435 gives the width and height in 8 pixel blocks, a byte each, so it carries frames up to
  2040×2040: there's no hop at 4K.
- MJPEG has no keyframes and nothing asks for a resend. A frame that loses a packet is dropped
  whole by the depacketiser, and the next one arrives intact.
- The mjpeg thread JPEG encodes and sends; the encode thread JPEG decodes each frame from the hop
  before it encodes it. Each has up to 3 frames waiting, and skips the oldest beyond that, as
  the encoder does without the hop.
- The decoded tile still shows the frames before the hop. Its overlay adds three lines for the
  hop: its bitrate and packets a frame; JPEG encode, packetise-and-send and decode times, and
  the time across; frames lost on the hop, frames damaged on it (their number no longer reads as
  SIPSorcery's decoder read it), and frames the JPEG encoder had no time for (skipped).
- Frames lost or damaged on the hop are SIPSorcery's, so they count against a run, and the
  status line names them.

## The screen

Three tiles of the same size:

1. **Source**: page A's test card, as drawn, before the browser encodes it.
2. **Decoded**: SIPSorcery's decoded frames, shown straight from the decoder through a shared
   memory buffer, before they're encoded again. It can be turned off (it costs a copy per frame),
   and is off by default above 1080p (see below).
3. **Output**: what page B decoded from SIPSorcery's stream.

The test card is made to show faults to the eye: colour bars and differently coloured corners
(swapped U and V, mirroring, cropping), a grey ramp and fine checkerboards (banding, blocking,
blur), a sweeping hand and a sliding block (freezes and stutter), a big frame number, and a white
A/V square that flashes as a beep sounds once a second. A barcode strip near the bottom carries
the frame number with a CRC, read back from the decoded frames by C# and from page B's frames by
the page, so a frame lost, repeated or too damaged to read is counted, and so is latency.

Each tile has a stats overlay and, below it, a strip of the last 30 s of events: keyframes,
keyframe requests, NACKs, freezes, missing or unreadable frames, and simulated loss. Hover over a
mark for details; click a picture to zoom all three.

The status line under the header sums it up: "Looks right", or what isn't (a size mismatch, a low
frame rate, latency over half a second, freezes, missing or unreadable frames in the last 10 s). It
is one line, always the same height, so problems coming and going never move the page; hover over
it for the whole text. The frame rate is judged on the frames page B decoded against the frames
page A actually sent, not the rate picked: when the source or the browser's encoder falls short,
the status line and the source tile say so separately rather than blaming SIPSorcery.

**A run passes** once page B has kept up for 10 s in a row with nothing wrong. Until then the badge
counts up ("Keeping up 6 s", filling green) or says "Check"; then it turns solid green, "✓ Passed",
and stays so for the run. Trouble after that still shows, in amber beside it ("but now: ..."). The
first 4 s ("Starting…") aren't held against a run, as the loop warms up then, but anything that
goes wrong later counts for 10 s, so after a glitch a run takes up to 20 s to pass. Stopping
leaves the result up: passed, or didn't pass and the longest stretch it kept up for. Changing a
picker starts a new run, and a new judgement.

What counts against a run is what SIPSorcery did: frames page B lost or got damaged after
SIPSorcery's decoder had read them (its encoder, leg B, page B), its decoder falling behind, and
codec errors. Frames already missing or damaged when SIPSorcery decoded them (not sent by page A,
lost on leg A, or damaged by page A's encoder) are said beside it, "N frames already damaged or
missing when SIPSorcery decoded them", but don't stop a pass. The host tells the page which frame
numbers its decoder never read, and page B's losses are split by those. In relay mode there's no
decoder to split them by, so everything page B loses counts.

## Sizes

320×240 up to 4K (3840×2160). Picking a size also picks bitrates that suit it (1.5 Mbit/s at
640×480, 4 Mbit/s at 1080p, 15 Mbit/s at 4K), which can be changed after. Above 1080p:

- The decoded tile starts off. Each frame shown there is copied into the shared buffer on
  SIPSorcery's decode thread and uploaded to the GPU on the page's main thread (25 MB a frame at
  4K, about 40 ms), which takes the main thread from the test card and from page B's frame
  reading: at 4K page A sends 23 fps instead of 30, and page B's counts miss frames the page
  never saw. Turn it on to look, not to measure.
- H264 is offered at the level the size needs (3.1 up to 720p, 4.0 for 1080p, 5.1 for 4K), and
  SIPSorcery's frame reassembly buffer is enlarged to hold a 4K keyframe.

At 4K the browsers are at their limit, not just SIPSorcery (on a 20-thread desktop, where the
whole loop uses about 6 cores):

- Page A's H264 encoder takes about 70 ms a frame, so it sends about 15 fps and its stats say it's
  limited by CPU. Its VP8 encoder keeps up (20 ms), so to see SIPSorcery's H264 encoder at 4K,
  send VP8 in and H264 out.
- Page B decodes 30 fps but the browser drops some frames after decoding (5 to 10%), latency
  rises to a few hundred ms, and there are occasional freezes.

There's no 8K: in WebView2 the browser couldn't capture and encode it in real time (4 frames
encoded in 15 s), and SIPSorcery's FFmpeg VP8 takes about 100 ms to decode an 8K frame and 180 ms
to encode one, so even a capable source would get 5 fps at best.

### Where missing frames come from

Counts on a tile include everything lost upstream of it, so read them left to right:

- **Source, "not encoded"**: frames the card drew that page A's encoder never sent (the browser
  drops frames when it's busy or its rate control says so).
- **Decoded, "missing"**: frame numbers that never came out of SIPSorcery's decoder: the source's
  plus any lost on leg A or dropped while the decoder waited for a keyframe.
- **Decoded, "skipped"**: decoded frames the encoder had no time for. Up to 3 wait; beyond that
  the oldest is skipped, so a slow encoder shows as skips rather than a growing delay.
- **Decoded, "dropped by encoder"**: frames the encoder took and gave nothing back for: its rate
  control dropped them to hold the bitrate. Only shown when there are some. h264.net's frame
  skipping is turned off here and av1.net's and vp9.net's frame dropping is off by default, so
  the managed encoders encode every frame they're given and a frame they can't keep up with shows
  as skipped.
- **Output, "missing"**: frame numbers page B's decoder never produced, read from the decoded
  frames themselves (not from what the display showed, which drops frames to fit its refresh
  rate). Frames the page had no time to read are counted as "not read", not as missing; frames
  the browser drops after decoding (at 4K it does) show as "dropped", and as missing.

A frame that can't be read is counted as "unreadable" only, not as missing as well (the frame
number after it used to count it again).

### Simulated trouble

- **Leg A, drop frames before decode**: whole frames thrown away before SIPSorcery's decoder, as if
  lost. The decoder carries on, so the picture breaks until a keyframe repairs it; with "ask page A
  for a keyframe" on, SIPSorcery sends page A a PLI after each drop.
- **Leg B, packet loss**: leg B runs through a small UDP relay (`LossyLink.cs`) that drops video RTP
  packets on their way to page B. Page B is told the relay is SIPSorcery and SIPSorcery is told the
  relay is page B, so ICE, DTLS and all the media go through it. Packets are dropped after
  SIPSorcery sent them, so they're in its resend buffer and page B's NACKs are answered, as on a
  real network: the overlay shows packets lost and packets SIPSorcery resent.
- **MJPEG hop, packet loss**: a relay between the hop's two sessions drops RTP packets (RTCP
  always gets through). It goes in steps of 0.1%, because a frame is many packets (27 at 640×480
  and 113 at 1080p at quality 75): at 0.5%, about 1 frame in 8 is lost at 640×480, and 4 in 10
  at 1080p.
- **Keyframe buttons**: a PLI to page A, or a forced keyframe from SIPSorcery's encoder.

## Things the app does that you should know about

- **Leg A's start bitrate**: SIPSorcery doesn't send REMB or transport-cc feedback, so the
  browser's bandwidth estimate never climbs past where it starts (around 300 kbit/s). Leg A's offer
  is given `x-google-start-bitrate` and `x-google-max-bitrate` so the browser sends at the chosen
  "browser bitrate" from the start.
- **vp8.net encodes sizes that are multiples of 16 only**, so other sizes (640×360, say) are cropped
  to fit and the overlay says so.
- **Relay mode** (Pipeline: relay) skips both codecs: leg A's frames go to leg B as they came. It's
  the baseline, the plumbing alone.
- **A fixed source size**: page A's video track is marked as "detail" content and its sender set
  to maintain resolution, so the browser sends the full size from the first frame instead of
  starting smaller and stepping up (which, with FFmpegVideoEncoder, would hit the size-change
  bug below).
- **The fake camera** runs at 30 fps (`--use-fake-device-for-media-stream=fps=30`): left alone,
  Chromium's runs at 20.
- **Page B's frames are read in a worker.** Reading a frame's barcode means reading it back from
  the GPU, which on the page's main thread holds up the test card's timer: page A then sends
  fewer frames and page B falls behind, which looks like frames lost in SIPSorcery. The worker
  keeps several reads in flight, and latency is measured by matching the frame the `<video>`
  shows to the one read by RTP timestamp, without reading its pixels.
- **Clocks**: latencies across the page and C# use an offset measured with a ping between them.

## Scripted runs

The same app runs a test and exits, for comparing runs or a future CI job:

```
TranscodeLoop.exe --exit-after 15 --stats run.json --capture run.png --capture-after 13 --loss-b 3
```

| Switch | |
|---|---|
| `--start` | start straight away |
| `--source card\|fake` | the test card, or Chromium's fake camera |
| `--size 640x480`, `--fps 30` | the source's size (up to `3840x2160`) and frame rate |
| `--mode transcode\|relay` | decode and encode, or pass frames through |
| `--codec-in`, `--codec-out` | `VP8`, `VP9`, `H264`, `H265` (out only, with `--try-h265`) or `AV1`. A codec a leg can't use isn't swapped for another: the run doesn't start, and a scripted one exits with `refused` in its stats |
| `--decoder`, `--encoder` | `vp8.net` or `ffmpeg`; `h264.net` decodes and encodes H264, `vp9.net` VP9, and `av1.net` encodes AV1 |
| `--mjpeg <quality>` | put the MJPEG hop in, at JPEG quality `50`, `75` or `90` (`0`, the default, leaves it out). Not above 2040×2040, so not at 4K |
| `--try-h265` | offer H265 out though WebView2 can't receive it (it crashes WebView2 158) |
| `--browser-kbps`, `--encoder-kbps` | bitrates for page A's encoder and SIPSorcery's (default: picked for the size) |
| `--drop-a <percent>` | leg A frames dropped before decode |
| `--no-drop-pli` | don't ask page A for a keyframe after a dropped frame, so only the decoder's own keyframe requests recover the stream |
| `--loss-b <percent>` | leg B video packets lost |
| `--loss-mjpeg <percent>` | the MJPEG hop's packets lost, 0 to 5 in steps of 0.1 |
| `--no-decoded-view`, `--decoded-view` | turn the decoded tile off, or on (it's off by default above 1080p) |
| `--capture <png>`, `--capture-after <s>` | a screenshot this long after both legs connect (default 10 s) |
| `--exit-after <s>` | close this long after both legs connect |
| `--stats <json>` | on closing, write SIPSorcery's counters and the page's, with the verdict (`page.verdict`: passed, after how long, the longest stretch kept up) |

Logs go to `%LOCALAPPDATA%\SIPSorcery\TranscodeLoop`.

## Found so far (November 2026)

What the runs turned up in SIPSorcery. Three are fixed on master; the rest are still open.

- **Fixed (#1937): colours from vp8.net's decoder were off.** `PixelConverter.I420toBGR` (and
  `BGRtoI420`) used the analogue YUV equations, with full-range luma and `2.302` where `2.032` was
  meant, instead of BT.601 limited-range YCbCr. The card's white (192) came out at 181 and its blue
  bar too bright, where the FFmpeg decoder's colours matched the browser's. All seven of
  PixelConverter's RGB/YUV converters now use BT.601 limited range.
- **Fixed (#1936): FFmpegVideoEncoder didn't follow a change of size.** When the frame size
  changed it set the encoder context's width and height but didn't reinitialise the encoder, so
  after page A started at 640×360 and moved to 1280×720, page B got the top-left 640×360 of each
  frame (and at 1080p, the top-left 960×540). It now reopens the encoder at the new size. The app
  keeps page A at one size anyway, so it never showed this after the first runs.
- **Fixed (#1938): libvpx-vp9 held 24 frames before its first output.** FFmpegVideoEncoder didn't
  set `lag-in-frames` for libvpx-vp9, so libvpx's default of 25 applied: page B showed "dropped by
  encoder 24" and every frame arrived about 800 ms late (860 ms at 720p and 1080p, 1.1 s at 4K). It
  now sets it to 0, and VP8 to VP9 at 720p has 59 ms latency and passes.
- **No bandwidth estimation feedback.** SIPSorcery sends no REMB or transport-cc, so a browser
  sending to it stays at its start bitrate (worked around above).
- **vp8.net at 720p.** Encoding takes 25 ms a frame (p95 29 ms), so at 30 fps about 1 frame in 8 is
  skipped, and its per-frame allocations cause around 2 gen-2 garbage collections a second. It
  also has no rate control yet: its output is about twice the browser's bitrate for the same
  picture. At 640×480 it keeps up; at 1080p it manages 14 fps (encode 70 ms).
- **FFmpeg at 1080p and 4K.** 1080p keeps up with VP8 and H264 (VP8 decode 4 ms, encode 15 ms;
  H264 decode 3 ms, encode 7 ms). At 4K, H264 decoding takes 14 to 21 ms and encoding about 32 ms
  (p95 35 to 40 ms), right at the 33 ms a frame lasts at 30 fps, so 1 to 4% of frames are skipped.
  VP8 doesn't keep up at 4K: decoding takes 24 ms and encoding about 50 ms, so about 1 frame in 3
  is skipped.
- **The other codecs, timed (November 2026, 30 fps).** Encode time per frame, p50 / p95 in ms
  (what page A sent made little difference, so ranges cover runs with different codecs in):

  | Encoder | 720p | 1080p | 4K |
  |---|---|---|---|
  | av1.net (AV1) | 2.5–2.9 / 3.5–3.9 | 4.7 / 6.5 | 16.7 / 23.5 |
  | ffmpeg libx264 (H264) | 3.4 / 4.2 | 7.0 / 8.3 | 32–33 / 37–39 |
  | ffmpeg libvpx-vp9 (VP9) | 4.4 / 9.6 | 8.8 / 11.5 | 33 / 55 |
  | ffmpeg libsvtav1 (AV1) | 7.8–8.1 / 12–13 | 17 / 24 | 72 / 104 |

  av1.net's output is much smaller than the FFmpeg encoders' (0.6 Mbps at 720p and 1 Mbps at
  1080p, where SVT-AV1 sends 2.5 and 5.2 Mbps), so this isn't like for like. FFmpeg's decoders take
  1.3 to 1.6 ms a frame at 720p and 2.7 to 3.1 ms at 1080p for all four codecs; at 4K, AV1
  (libdav1d) takes 12.5 ms, VP9 19 ms and VP8 19 to 21 ms. Runs that passed: VP8 to H264 at 720p,
  VP8 to AV1 with av1.net at 1080p, VP9 or AV1 to H264 at 1080p, and (since #1938) VP8 to VP9 at
  720p. Nothing passes at 4K: H264
  encoding is right at the 33 ms limit (as above), and with av1.net the VP8 decoder slows to 27 ms
  (p95 39 ms) while av1.net encodes alongside it, so about 1 frame in 5 is skipped.
- **H265 out crashes WebView2: Edge's bug, not SIPSorcery's.** Edge and WebView2 (157 and 158)
  are built without libwebrtc's H265 support, yet with `WebRtcAllowH265Receive` on they agree to
  receive H265 with no depacketiser behind it, so the first H265 RTP packet crashes the renderer
  (access violation, a call through a null pointer in `RtpVideoStreamReceiver2::ReceivePacket`).
  One packet holding a VPS is enough. Chrome 158, on the same Chromium, decodes SIPSorcery's H265
  cleanly, and SIPSorcery's RTP passes an independent RFC 7798 check. The same missing code is why
  WebView2 can't send H265. H265 out is now greyed for WebView2; if a run crashes the renderer
  anyway, the app stops it, reloads the page and shows what happened.
- **Chromium's VP9 and AV1 encoders leave blocks stale.** At 720p about 1 in 3 of page A's VP9
  frames, and 1 in 8 to 1 in 12 of its AV1 frames, have one or more 64×64 blocks over the strip
  still showing an earlier frame (the CRC cells hold the previous frame's values). SIPSorcery's
  decoder sees the same, and so does page B in relay mode (157 VP9 and 55 AV1 frames in 10 s), so
  it's in page A's bitstream rather than anything SIPSorcery does. It didn't show over the strip
  at 1080p. The verdict lists these as already damaged when SIPSorcery decoded them, not as a
  problem, except in relay mode. For VP9 this is a shortcut in libvpx's realtime CBR mode
  decision, which vp9.net's encoder has too (see vp9.net's stale blocks below).
- **SVT-AV1's output loses frames on page B.** Page B can't read 9 to 18 frames in 10 s at 720p,
  and about 107 at 1080p, that SIPSorcery's decoder read fine. av1.net's AV1 goes through the same
  packetiser and arrives clean, so it's more likely in what SVT-AV1 encodes (perhaps the same
  stale blocks as above) than in the RTP path. Not yet looked into.
- **h264.net, the OpenH264 port's decoder (h264-port branch).** H264 from page A decodes cleanly:
  no decode errors or unreadable frames in 25 s runs at 640×480, 720p and 1080p. It takes 1.3 ms
  a frame at 640×480, about 4 ms at 720p and 8.1 to 8.6 ms at 1080p (p95 under 10 ms), about 3
  times FFmpeg's decoder (1.3 ms at 720p, 3 ms at 1080p). With 3% of frames dropped before decode
  and `--no-drop-pli`, its `KeyFrameRequired` asks page A for a keyframe after each drop and the
  stream recovers within a few frames (88 unreadable in 25 s). FFmpeg's decoder gives no such
  signal: 704 of its 744 frames stayed unreadable. At 1080p, page B drops about 14 frames once,
  about 2 s into each h264.net run, and asks for a keyframe; runs with FFmpeg's decoder don't. It
  looks like a startup race between page B getting ready and the first keyframe, but hasn't been
  looked into.
- **av1.net skips its first second.** About 26 frames are skipped at the start of each run before
  its first frame comes out, then it keeps up. It sends one keyframe, at the start, where the
  FFmpeg encoders send one a second. At 720p page B can't read 1 or 2 of its frames in some runs.
- **vp9.net, the libvpx VP9 port (vp9-port branch).** VP9 from page A through vp9.net's decoder
  and encoder and back to page B: no decode or encode errors. At 640×480 it decodes in 3.1 ms a
  frame and encodes in 12.8 ms (p95 15.7 ms, speed 7, 1 Mbit/s), and a 25 s run passes, kept up
  for 21.5 s. Like av1.net it skips a burst of frames, 37 to 43, in the first seconds, then keeps
  up: its first six frames take 85 to 330 ms each (0.9 s in all) while the JIT compiles the
  encoder. About 290 of 765 frames from page A were unreadable at 720p, with FFmpeg's decoder too
  (281 of 616): page A's VP9 at about 400 kbit/s is too soft for the barcode, not a decoder fault.
  With SIMD kernels and threads (4 tile columns) it keeps up at 1080p: decoding page A's VP9 takes
  13 to 14 ms a frame (to BGR, p95 under 19 ms; with FFmpeg encoding after it, the run passes),
  and encoding 17.7 to 19.7 ms (p95 19 to 23 ms, 4 Mbit/s asked, 2 to 3.7 sent); at 720p, 9 ms on
  4 threads and 15 ms on one. Frames are skipped only in the first seconds, while the JIT warms
  up (47 to 69 at 1080p). At first the runs didn't pass, because page B couldn't read the strip
  in many of vp9.net's frames: 12 to 25 in 25 to 45 s with VP9 in at 1080p, 200 in 40 s with VP8
  in at 1080p, about 300 in 30 s at 720p, on 1 thread as on 4. That was libvpx's own behaviour
  with libwebrtc's settings, the same as Chromium's stale blocks above; vp9.net now leaves out the
  line of libvpx behind it, and the runs pass (next point).
- **Fixed on the vp9-port branch: vp9.net's stale blocks, from libvpx's realtime CBR skip test.**
  In each frame page B couldn't read, one 64×64 block over the strip is an exact copy of the frame before. Its two cells
  changed in opposite directions, one black to white and the other white to black. In CBR, libvpx's
  realtime mode decision checks whether a block's residual can be skipped
  (`model_rd_for_sb_y_large` in `vp9_pickmode.c`, used for blocks of 32×32 and up at speed 7 and
  above, and 64×64 and its halves below). It checks each transform block's DC, but skips that
  check when the residual over the whole block sums to nearly nothing (`|| sse == var`, true when
  the sum is within ±64 over 64×64 pixels). The two cells' changes cancel, so the block is coded
  as skipped and keeps the old cells. It's the same shortcut as libaom's, which av1.net hit.
  Found offline, with the card drawn in C# and sent through the encoder and the decoder:
  - 720p at 2 Mbit/s: 105 of 300 frames unreadable, 89 when the card is first put through VP8 as
    page A does. 1080p at 4 Mbit/s on 4 threads: 36 of 300 (23 of 200 through VP8).
  - The C-only libvpx build the port is checked against gives byte-identical output for the same
    frames, with the same 39 of 150 unreadable, so it's not a port bug.
  - Logged at the decision: frame 30, block (13,10), 64×64 with 8×8 transforms. The residual sums
    to 0, so sse == var (98,224,128: 2,048 pixels of ±219). Each 8×8 block's DC energy (3.07
    million) is far over the threshold (5), yet the block is coded as skipped.
  - Taking out `|| sse == var` in that function alone leaves no unreadable frames, at the same
    bitrate and speed.

  No CBR setting avoids it. Speed 5 to 9, aq-mode 0, undershoot, a minimum q of 10, threads and
  noise sensitivity change nothing (the denoiser isn't built in). A static threshold of 100 or 1000
  halves the count. VBR avoids it, because libvpx only uses this test in CBR, which is why FFmpeg's
  libvpx-vp9 (VBR) loses none here. Each column below is how vp9.net's encoder was set up:

  | TranscodeLoop run, 30 fps | CBR, as libwebrtc (now) | VBR | CBR, `sse == var` shortcut removed |
  |---|---|---|---|
  | 1080p, VP8 in, 40 s | 72 unreadable, fails; 19.6 / 22.5 ms; 3.96 Mbit/s | none, passes (2 runs); 19.0–20.7 / 23.0–25.8 ms; 2.7–3.0 Mbit/s | none, passes; 20.6 / 23.9 ms; 3.97 Mbit/s |
  | 1080p, VP9 in (vp9.net decodes), 40 s | 30, fails; 18.2 / 21.4 ms; 2.14 Mbit/s | none, passes; 19.5 / 22.8 ms; 1.94 Mbit/s | none, passes; 18.0 / 20.3 ms; 2.06 Mbit/s |
  | 720p, VP8 in, 30 s | 334, fails; 9.4 / 11.0 ms; 1.94 Mbit/s | none, passes; 8.9 / 11.0 ms; 1.51 Mbit/s | none, passes; 9.0 / 10.8 ms; 2.09 Mbit/s |

  (Frames page B couldn't read; encode time p50 / p95; the bitrate page B received, with 4 Mbit/s
  asked at 1080p and 2 at 720p.)

  VBR has three costs. On the card it sends 10 to 30% less than asked, where CBR fills the
  budget. It's no longer what libwebrtc does. And on a still, noisy picture it's much slower:
  31 ms a frame instead of 21 at 1080p on 4 threads (offline, the card with ±2 noise), because
  without CBR's large-block test those blocks get a full mode search. On moving camera-like frames
  it costs nothing (29 ms either way). Page B froze once in two of the three 1080p VBR runs, but a
  run with the shortcut removed froze once too, so the freezes probably aren't VBR's.

  So vp9.net stays on CBR and leaves the shortcut out. The change is made in the C, by the port's
  `refharness/tools/fixes.py`: the port is translated with it, and the C reference build the tests
  compare against compiles the same fixed file, so the two stay byte-exact. The 43 encoder scripts
  from before give the same packets as upstream libvpx. A new one, `enc-s7-cells` (black and white
  cells swapping on grey), is where the two differ. `StaleBlockTests` checks the decoded cells:
  355 of 900 cell pairs were stale before, none after. TranscodeLoop runs with the fix, 4 threads:

  | Run, 30 fps | Unreadable | Verdict | Encode p50 / p95 | Page B received |
  |---|---|---|---|---|
  | 1080p, VP8 in, 40 s | none | passed | 14.8 / 19.4 ms | 2.9 Mbit/s |
  | 1080p, VP9 in (vp9.net decodes, 11.7 / 13.7 ms), 40 s | none | passed | 14.8 / 18.1 ms | 2.2 Mbit/s |
  | 720p, VP8 in, 30 s | none | passed | 9.7 / 11.5 ms | 2.0 Mbit/s |

  Page B froze twice (1 s in all) in the first of those runs, and not in the others.

- **The MJPEG hop (December 2026, with the #1387 fixes).** At quality 75 the card is 27 packets a
  frame at 640×480 (7.6 Mbit/s) and 113 at 1080p (32 Mbit/s). No frames were lost or damaged on
  the hop in runs of 20 to 40 s: 640×480 VP8 in and out (vp8.net), 1080p H264 (h264.net) to AV1
  (av1.net), and 1080p H264 to H264 (FFmpeg), which passed after 14 s. At 1080p, GDI+ encodes a
  frame in 5 to 8 ms (p95 7 to 11), packetising and sending it takes 1.8 to 1.9 ms, and decoding
  7 to 9 ms (p95 10 to 12); at 640×480, about 1 ms each. With 0.5% loss on the hop at 640×480,
  79 packets were dropped in 20 s and 73 frames lost, none damaged: the depacketiser drops each
  frame that lost a packet rather than hand on a broken one.
