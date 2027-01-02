# SIPSorcery.Cli

The **`sipsorcery`** command: SIP and WebRTC from the command line, built on the
[SIPSorcery](https://github.com/sipsorcery-org/sipsorcery) library. It does two jobs:

- **Diagnostics and benchmarking.** The protocol nouns (`sip`, `stun`, `ice`, `turn`, `webrtc`) carry
  probe/test/benchmark verbs: connectivity checks, test calls, registration and load, echo-test peers
  and video pipeline benchmarks. Not a general softphone.
- **Stream routing.** The top level `route` verb treats a media **stream** as the
  primitive and attach edges to it, moving live media between SIP, WebRTC, the major realtime fabrics
  (Cloudflare Realtime, LiveKit) and AI agents (OpenAI Realtime).

It is human and agent friendly: every verb supports `--json` and meaningful exit codes.

> The diagnostics verbs used to ship as the separate `SIPSorcery.Diagnostics` tool (the
> `sipsorcery-diags` command). They are now part of this tool with the same nouns and verbs, so
> `sipsorcery-diags sip options ...` becomes `sipsorcery sip options ...`.

## Install

```bash
dotnet tool install -g SIPSorcery.Cli --prerelease
```

```bash
sipsorcery sip options music@iptel.org
sipsorcery route --from testpattern --to out.ivf -d 10
```

## Diagnostics

```bash
# SIP ping: send an OPTIONS request and report the response.
sipsorcery sip options music@iptel.org
sipsorcery sip options tcp:sip.example.com:5060
sipsorcery sip options sips:secure.example.com -t 10 -v

# SIP call: place a call, send a test audio source and report on the media received.
# No audio devices are used; received audio renders via ffplay, a WAV file, or raw PCM
# on stdout. ffmpeg/ffplay act as the cross platform audio device layer
# (winget/brew/apt install ffmpeg).
sipsorcery sip call music@iptel.org --audio play           # listen via ffplay
sipsorcery sip call music@iptel.org --scope                # live spectrum + level in the terminal
sipsorcery sip call music@iptel.org --audio play --scope   # listen AND watch: --scope renders on
                                                           # stderr so it composes with any --audio
sipsorcery sip call music@iptel.org --audio rx.wav -d 10   # record 10s to a WAV file
sipsorcery sip call music@iptel.org --audio - > rx.pcm     # raw s16le PCM on stdout
                                                           # (the result moves to stderr)
sipsorcery sip call 100@pbx.example.com -u user --password pass --play tone --send-dtmf 123

# SIP register: register an account with a registrar and report the result.
sipsorcery sip register sipsorcery.com -u myuser --password mypass
sipsorcery sip register tls:sip.example.com -u myuser --password mypass -d 30  # hold 30s then remove
sipsorcery sip register sipsorcery.com -u myuser --password mypass --keep      # leave registered
sipsorcery sip register sipsorcery.com -u myuser --digest-store myuser.digest

# SIP digest: create a digest store file for passwordless registration.
sipsorcery sip digest --username myuser --realm sipsorcery.com --password mypass --out myuser.digest

# SIP load: generate concurrent OPTIONS load and report aggregate timing/success stats.
sipsorcery sip load myserver.org -c 1000 -x 25            # 1000 requests, 25 in flight at once
sipsorcery sip load myserver.org -c 100 -x 10 -p 1        # each worker waits 1s between requests
sipsorcery sip load myserver.org -c 100 -x 10 --break-on-fail --hep 192.168.0.10

# The SIP verbs can mirror their traffic to a HEPv3 capture server (HOMER, heplify-server,
# sipcapture.org) so the exchange shows up as a call ladder diagram:
sipsorcery sip options music@iptel.org --hep "127.0.0.1:9060"
sipsorcery sip call music@iptel.org --hep "192.168.0.10:9060;myHep;42"   # host:port;password;agentId

# STUN lookup: report this machine's public IP address and port.
sipsorcery stun lookup stun.cloudflare.com
sipsorcery stun lookup stun:stun.l.google.com:19302

# ICE gather: gather candidates and verify STUN/TURN connectivity.
sipsorcery ice gather
sipsorcery ice gather --stun stun:stun.cloudflare.com
sipsorcery ice gather --turn "turn:turn.example.com;user;pass" --relay-only
sipsorcery ice gather --key-id <key-id> --token <api-token> --relay-only   # Cloudflare TURN health check

# TURN allocate: check a single TURN server can allocate a relay socket and report the relay address.
# A focused, relay-only credential/health check (use "ice gather" to see all candidate types at once).
sipsorcery turn allocate turn:turn.example.com:3478 -u user -p pass
sipsorcery turn allocate "turn:turn.example.com:3478?transport=tcp" -u user -p pass
sipsorcery turn allocate turns:turn.example.com:5349 -u user -p pass -t 12
# A turns: or stuns: server's certificate has to be valid for its host name and chain to a trusted
# root. --insecure (turn allocate, ice gather, webrtc echo) accepts any, for a self signed test server.
sipsorcery turn allocate turns:127.0.0.1:5349 -u user -p pass --insecure
# Or check Cloudflare TURN: omit the url and pass (or set CLOUDFLARE_TURN_KEY_ID/CLOUDFLARE_API_TOKEN)
# the key ID and token; short lived credentials are fetched and that relay is allocated.
sipsorcery turn allocate --key-id <key-id> --token <api-token>
sipsorcery turn allocate --transport udp        # turn:3478?transport=udp instead of turns:443

# WebRTC WHEP: Video sink, full connection (ICE, DTLS, SRTP) to a WHEP endpoint, verifies media arrives.
# Publish to the same stream key first to get media flowing. FFmpeg can publish to
# Broadcast Box (https://b.siobud.com/) using:
ffmpeg `
  -re `
  -f lavfi -i testsrc=size=1280x720 `
  -f lavfi -i sine=frequency=440 `
  -pix_fmt yuv420p -vcodec libx264 -profile:v baseline -r 25 -g 50 `
  -acodec libopus -ar 48000 -ac 2 `
  -f whip -authorization "mystreamkey" `
  "https://b.siobud.com/api/whip"
sipsorcery webrtc whep https://b.siobud.com/api/whep --token mystreamkey

# Received video can be rendered or captured (decode is delegated to the consumer, so no
# video codecs are needed in-process). H264 is written as Annex B, VP8 in an IVF container.
sipsorcery webrtc whep https://b.siobud.com/api/whep --token key --video play       # ffplay window
sipsorcery webrtc whep https://b.siobud.com/api/whep --token key --video rx.h264    # capture to file
sipsorcery webrtc whep https://b.siobud.com/api/whep --token key `
 --video - | mpv --vo=tct - # bitstream on stdout: video IN the terminal (the result moves to stderr)
# mpv is a media player with terminal renderers (https://mpv.io/installation/):
#   winget install mpv          (Windows)
#   brew install mpv            (macOS)
#   sudo apt install mpv        (Debian/Ubuntu)
# Windows PowerShell 5.1 corrupts binary data in pipes; run pipelines like the above
# under cmd or PowerShell 7.4+. If mpv does not detect the format from a pipe, add
# --demuxer-lavf-format=h264 (or ivf for VP8).
# --decode (like whip-server) decodes in-process with the SIPSorcery FFmpeg decoder and sends raw
# RGB to the sink instead of the encoded bitstream. The result JSON includes videoFps either way.
sipsorcery webrtc whep https://b.siobud.com/api/whep --token key --video play --decode

# WebRTC WHIP server: accept a publish directly from ffmpeg/OBS and report on the media,
# including sequence anomalies. Useful for isolating where stream problems originate.
sipsorcery webrtc whip-server --listen http://localhost:8080/whip --token test -d 10
ffmpeg `
  -re `
  -f lavfi -i testsrc=size=640x360 `
  -f lavfi -i sine=frequency=440 `
  -pix_fmt yuv420p -c:v libx264 -profile:v baseline -r 25 -g 50 `
  -c:a libopus -ar 48000 -ac 2 `
  -f whip -authorization "test" `
  "http://localhost:8080/whip"

# WebRTC loopback: a self-contained encode -> network -> decode loop in ONE process. It runs the same
# receive engine as whip-server and, in-process, publishes a generated test pattern to it with the
# SIPSorcery library (the same publisher as "webrtc whip"), so no second terminal and no startup race.
# Resolution presets are 360p/480p/720p/1080p/1440p/4k (or --size WxH), with --encoder (vp8.net or
# ffmpeg), --fps, --codec (ffmpeg: h264, h265, vp8, vp9 or av1), --bitrate and --video. The result JSON reports both
# the send side (publishedFps) and the receive side (videoFps), so it doubles as a quick throughput check.
# videoEncode/videoDecode flag whether an encoder/decoder actually ran in-process for the test
# (videoEncode is false when --pre-encode replays a bitstream; videoDecode follows --decode).
sipsorcery webrtc loopback --preset 1080p -d 10                 # 1080p30 loop, measure send + receive fps
sipsorcery webrtc loopback --preset 720p --video play -d 30     # publish + view the received stream
# --pattern picks the generated video: testcard (colour bars, a moving block and a frame counter, easy
# to check by eye: a frozen block or a skipping counter is a problem) or texture (a busy shifting
# pattern that keeps the encoder working, used by the benchmarks). The default, auto, uses testcard
# when --video shows or saves the video and texture for headless runs; "webrtc whip" defaults to
# testcard except with --max-rate.
# By default received frames are passed straight to the sink (ffplay decodes them). Add --decode to
# instead decode in-process and send raw RGB to the sink, so the picture goes through the library's
# decode path. --decoder selects ffmpeg (default, any codec; needs the FFmpeg libraries) or vp8.net
# (managed Vpx.Net, VP8 only -- and only reliable on vp8.net-encoded VP8; it can crash on FFmpeg's VP8).
sipsorcery webrtc loopback --video play --decode -d 30          # library-decoded (ffmpeg), rendered raw
sipsorcery webrtc loopback --video frames.rgb --decode -d 30    # capture raw rgb24 to a file
sipsorcery webrtc loopback --encoder vp8.net --codec vp8 --decode --decoder vp8.net --video null -d 10  # managed VP8 round-trip
sipsorcery webrtc loopback --encoder ffmpeg --codec av1 --preset 720p --decode --video null -d 10       # AV1 (or h265/vp9) library round-trip
# To measure the DECODE stage on its own, add --pre-encode N: it encodes N frames once before
# connecting, then replays that bitstream, so no encoding runs during the window (the encoder is out
# of the hot loop and not competing for CPU). Pair it with --decode --video null for headless decode.
sipsorcery webrtc loopback --preset 1080p --fps 120 --pre-encode 300 --decode --video null -d 10
# --max-rate sends flat out (ignoring --fps). With --pre-encode and no --decode it gives the pure
# transport ceiling (packetise -> SRTP -> socket -> depacketise, no codec): the pipeline's theoretical max.
sipsorcery webrtc loopback --preset 1080p --pre-encode 300 --max-rate -d 10
# WebRTC WHIP publish (library sender): publish a generated test pattern to a WHIP endpoint using the
# SIPSorcery stack itself -- the full SEND pipeline (generate -> encode -> RTP/SRTP -> ICE/DTLS). It
# is the counterpart to "video-bench", which measures the encoder but stops before the network.
# --encoder vp8.net (managed Vpx.Net VP8, no native deps) or ffmpeg (--codec h264/h265/vp8/vp9/av1); presets/--size,
# --fps, --bitrate and --max-rate (flat out, local receiver only). Reports frames sent, achieved vs
# target fps and encode ms/frame, so e.g. vp8.net's ceiling vs ffmpeg H264 at 720p is obvious.
sipsorcery webrtc whip http://localhost:8080/whip --preset 720p --fps 30 --encoder ffmpeg
sipsorcery webrtc whip https://b.siobud.com/api/whip --token key --preset 1080p --encoder ffmpeg
# To exercise an ALL-LIBRARY path (no ffmpeg muxer, both ends are SIPSorcery), point it at a
# "webrtc whip-server" running as the ingest in another terminal, or use "webrtc loopback" (above) to
# run the publisher and receiver in a single process.

# WebRTC browser interop test: check the library's video packetiser and depacketiser against a REAL
# external implementation (libwebrtc, in Chrome) rather than against itself. "webrtc loopback" is
# introspective -- it packetises and depacketises with the same code, so a packetiser and a
# depacketiser that share a misreading of an RFC agree with each other perfectly and the loopback
# stays green. Only an independent implementation on the other end finds that class of fault, and a
# browser is the one almost every real deployment is talking to.
#
# The verb serves a self-contained page on one localhost port (no camera, no permission prompt: the
# page draws its own test pattern into a <canvas> and publishes canvas.captureStream). Open the
# printed URL, or pass --open. http://localhost is a secure context, so no TLS is needed; testing
# from ANOTHER DEVICE would need HTTPS, which this verb does not serve.
sipsorcery webrtc browser-test --video-codec vp8 -d 10 --open
sipsorcery webrtc browser-test --video-codec av1 --preset 720p -d 20 --json
# --mode picks the direction:
#   publish (default) - the browser publishes its canvas and the CLI receives. One encode in the
#                       path, so a fault is ours: libwebrtc's packetiser into OUR depacketiser.
#   echo              - the CLI publishes a generated test card and the page hands the track back.
#                       NOTE a browser cannot bounce RTP the way "webrtc echo-server" does with
#                       SendRtpRaw: feeding an ontrack track into a sender makes Chrome DECODE and
#                       RE-ENCODE it, so the return leg is Chrome's own bitstream, not ours coming
#                       back. That is still the test worth having (our packetiser into Chrome's
#                       depacketiser out, Chrome's packetiser into ours back), but there is no
#                       byte-exact comparison: judge it on decode success and frame counts. Echo
#                       mode encodes in-process and so needs the FFmpeg shared libraries.
sipsorcery webrtc browser-test --mode echo --video-codec h264 -d 10 --open
# --video-codec pins the codec on BOTH ends -- the CLI offers only that codec, and the page pins it
# with transceiver.setCodecPreferences() over the filtered capability list (the supported API, no SDP
# munging) -- so a green run is evidence about THAT codec rather than about whatever the two happened
# to agree on. The capability list is filtered by mime type only, so the browser keeps all its fmtp
# variants (e.g. every H264 profile it offers) and the CLI still picks the one it supports.
#
# The result carries BOTH sides, which is the thing loopback can never do: ours (videoPackets,
# videoLost, videoFrames, videoFps) and the browser's own pc.getStats() view (framesEncoded,
# framesDecoded, framesDropped, freezeCount, keyFramesDecoded, pliCount, nackCount). The signature
# worth knowing: a climbing pliCount or freezeCount while videoLost stays 0 means every packet
# arrived and a usable frame still could not be assembled -- a packetisation or reassembly fault,
# not a network one.
#
# Keep the tab VISIBLE. A background tab throttles the page's timers (setInterval is clamped to
# about 1s), which does not invalidate the interop result but collapses the frame rate and makes the
# sample far too small to be worth much.
#
# h265 is conditional rather than unavailable. A browser's H265 SEND support rides on a HARDWARE
# encoder, so the same Chrome version has it on one machine and not on another. Where it is present
# (Chrome on Windows advertises level-id=93;profile-id=1;tier-flag=0;tx-mode=SRST) h265 tests end to
# end like any other codec; where it is absent the page detects that from
# RTCRtpSender.getCapabilities and says so instead of timing out. An h265 PASS is therefore only
# evidence about the browser and machine that ran it.
#
# Verified against Chrome on Windows, publish mode, 640x360@30 for 10s, every codec frame-exact with
# zero sequence gaps and zero PLIs: vp8 (291 encoded / 291 depacketised), vp9 (244/246), h264
# (238/238), av1 (291/291) and h265 (220/220).

# WebRTC echo test (https://github.com/sipsorcery/webrtc-echoes): the echo-server answers offers
# and echoes RTP and data channel messages; the echo client verifies the data channel round trips.
# The two pair for a self-contained interop test. The client reports the candidate pair ICE
# nominated and the socket carrying it (selectedCandidatePair in --json): local and remote
# candidates, the transport (udp, or tcp/tls to a TURN server) and the socket's two ends, where the
# remote end is the TURN server when the pair is relayed.
#
# Media is opt in. By default the client offers a PCMU audio track and a data channel and sends no
# media, which is all the webrtc-interop echo servers are required to handle. --send-audio sends a
# PCMU tone on that track, --send-video adds a VP8 video track (the offer only changes with this one)
# and sends a test pattern; either runs for --duration seconds (default 5) and the run then also
# needs media of that kind back. The result carries RTP packet counts both ways (audioPacketsSent,
# audioPacketsEchoed, videoPacketsSent, videoPacketsEchoed). A server that bounces RTP returns every
# packet; one that decodes and re-encodes (aiortc) returns its own packets, so its counts differ.
# Of the webrtc-interop echo servers, pion, webrtc-rs and aiortc have no data channel echo (they only
# do the Peer Connection test and reflect media): run those with --no-data.
sipsorcery webrtc echo-server --listen http://localhost:8080/    # run the echo server (ctrl-c to stop)
sipsorcery webrtc echo http://localhost:8080/offer               # echo client against any echo server
sipsorcery webrtc echo http://localhost:8080/offer --stun "turn:turn.example.com;user;pass" --relay-only
sipsorcery webrtc echo http://localhost:8080/offer --send-audio --send-video -d 10   # media round trip too

# WebRTC video bench: measure the video SEND pipeline (no peer connection, DTLS or socket) to
# answer "can this machine sustain a target resolution and frame rate", default 1080p30. The
# pipeline is measured in stages via --encoder so the bottleneck can be isolated: none packetises
# a target-sized frame flat out (the RTP packetisation ceiling), vp8.net adds the managed Vpx.Net
# codec, and ffmpeg/ffmpeg-piped add the native FFmpeg encoder in-process or via an external
# ffmpeg process. --codec selects vp8, vp9, h264, h265 or av1: the in-process ffmpeg stage does all
# five, vp8.net is VP8 only and ffmpeg-piped does vp8/vp9 (IVF). Exits 0 if the target fps is met, 1 if below.
sipsorcery webrtc video-bench                                      # 1080p30, packetise only
sipsorcery webrtc video-bench --encoder vp8.net --fps 30           # managed VP8 codec
sipsorcery webrtc video-bench --encoder ffmpeg --codec h265 --width 1280 --height 720 --fps 60
sipsorcery webrtc video-bench --encoder ffmpeg --codec vp9 --preset 4k --fps 30
sipsorcery webrtc video-bench --all --preset 1080p                 # benchmark vp8/vp9/h265/av1 in one run
sipsorcery webrtc video-bench --encoder ffmpeg-piped --cpu-used 8 --threads 4 -d 10
# libvpx tuning (--deadline, --cpu-used, --threads) applies to the VP8/VP9 ffmpeg stages; for H264/H265
# the encoder uses its own realtime defaults. AV1 uses the SVT-AV1 encoder by default (--av1-encoder
# selects another, e.g. av1_nvenc; --av1-preset tunes its speed). The in-process ffmpeg stage needs the
# FFmpeg shared libraries (winget/brew/apt install ffmpeg, or --ffmpeg-path).

```

#### SIP call ladders in the terminal with sngrep

[`sngrep`](https://github.com/irontec/sngrep) can act as a HEP *receiver* and draw call
ladders right in the terminal, no database or web UI needed. Start it listening, then point
`--hep` at it:

```bash
sngrep -L udp:0.0.0.0:9060
sipsorcery sip call music@iptel.org --hep 127.0.0.1:9060 -d 5
```

The call appears in the sngrep calls list as it happens; arrow keys to select, Enter for the
ladder. This shows only the traffic the CLI itself sends and receives; for ladders of other
processes' SIP run `sngrep` in its normal sniffing mode (`sudo sngrep -d any port 5060`).

sngrep is not available natively on Windows, but it runs well under WSL2. **Note:** WSL2's
default NAT networking only forwards `localhost` for TCP, so HEP (UDP) to `127.0.0.1` is
silently dropped. Either target the WSL IP (`wsl hostname -I`) instead of `127.0.0.1`, or
switch WSL to mirrored networking, which makes `127.0.0.1` work in both directions for UDP.
For mirrored mode add to `%UserProfile%\.wslconfig`:

```ini
[wsl2]
networkingMode=mirrored
```

then `wsl --shutdown` and reopen WSL.

Every verb supports `--json` for a machine readable result on stdout (logs always go to
stderr, so JSON output is pipeable):

```bash
sipsorcery sip options music@iptel.org --json
```

```json
{
  "success": true,
  "destination": "sip:music@iptel.org",
  "statusCode": 200,
  "reasonPhrase": "OK",
  "server": "kamailio",
  "remoteEndPoint": "udp:212.79.111.155:5060",
  "durationMs": 86
}
```

## Streams

```bash
# Route (v0.1): wire a source edge to one or more sink edges over a stream graph. The stream is the
# noun; --from / --to attach edges to it. The graph repacketises, it does not transcode -- frames
# travel encoded from source to sink. See "The route verb" below.
sipsorcery route --from testpattern --to out.h264 -d 10         # generate H264, record to Annex B
sipsorcery route --from testcard --to web                      # a test card (colour bars, clock, frame counter) in VP8: needs no ffmpeg
sipsorcery route --from testpattern --to play                  # generate H264, watch in ffplay
sipsorcery route --from testpattern --to play --to out.h264    # tee: watch AND record at once
sipsorcery route --from whep:https://b.siobud.com/api/whep --to out.ivf --token key  # record a live WebRTC stream
sipsorcery route --from sip:music@iptel.org --to whip:http://localhost:8080/whip      # bridge a SIP call to WebRTC
sipsorcery route --from sip:music@iptel.org --to whip:http://localhost:8080/whip --scope  # ...and add an audio-scope video
sipsorcery route --from testpattern --to whip:https://b.siobud.com/api/whip --token key  # publish to Broadcast Box (H264 + opus, both now the default)
sipsorcery route --from testpattern --to web                   # watch in a browser: self-hosts a WHEP server + player on http://localhost:8080
sipsorcery route --from sip:music@iptel.org --to web:9000 --scope          # bridge a SIP call (opus if the peer supports it, else G.711 auto-transcoded) to a browser page with an audio-scope video
sipsorcery route --from testpattern --to sip:view@127.0.0.1:5080           # call a SIP phone and send it the stream, e.g. the Softphone v2 example started with --auto-answer
sipsorcery route --from testpattern --to livekit:demo-room                 # publish into a LiveKit room (creds via --url/--api-key/--api-secret or LIVEKIT_* env)
sipsorcery route --from livekit:demo-room --to web                         # ...and in a SEPARATE process, subscribe to that room and watch it in a browser
sipsorcery route --from testpattern --to cloudflare                        # publish into a Cloudflare Realtime SFU session (creds via --app-id/--token or CLOUDFLARE_APPID/CLOUDFLARE_API_TOKEN)
sipsorcery route --from cloudflare:<sessionId> --to web                    # ...and in a SEPARATE process, pull that session (id printed by the sink) and watch it in a browser

# Two-way: with --duplex, or automatically when either end is an agent, --from and --to each send to and
# receive from the other (full duplex). Two-way endpoints: web (a browser mic+speaker page), term (the
# terminal: mic via ffmpeg, Matroska on stdout), agent (an Azure speech-to-text -> LLM -> Azure
# text-to-speech voice agent), openai (the OpenAI Realtime API) and sip:<uri> (a phone call, transcoded
# G.711 <-> Opus). See "Two-way routes" below.
sipsorcery route --from web --to agent                    # open a browser and TALK to an Azure voice agent (e.g. Max Headroom)
sipsorcery route --from web --to openai                   # ...or talk to an OpenAI Realtime agent (OPENAI_API_KEY)
sipsorcery route --from web --to openai --avatar          # ...with a lip-synced video face (the photoreal Wav2Lip Max Headroom head)
sipsorcery route --from sip:alice@example.com --to agent  # ...or let a PHONE caller talk to the agent (G.711 <-> Opus transcoded)
sipsorcery route --from term --to openai --avatar | mpv --vo=tct --profile=low-latency -   # ...or talk from the TERMINAL (headphones!)
sipsorcery route --from term --to sip:alice@example.com --duplex | mpv -   # no agent, so ask for two-way: a phone call from the terminal


# The realtime fabrics (Cloudflare, LiveKit, OpenAI) have no standalone verbs: each is reached as a
# route edge, shown above. The probe/test verbs for them (turn allocate, ice gather, webrtc ...)
# are listed under Diagnostics.
```

### The route verb

`route` is the first cut of the stream router: rather than a one-shot diagnostic, it treats a media
**stream** as the primitive and lets you attach **edges** to it. A graph is a source node, one or more
sink nodes, and the directed edges between them; a routing decision is just a mutation of that graph.
v0.1 implements the simplest shape — one source fanned out to N sinks (a free tee).

Two design rules carry through from the bigger picture:

- **Repacketise, not transcode.** Frames travel the edges still encoded (VP8 stays VP8, H264 stays
  H264). The tool stands in the media path only far enough to depacketise and re-emit; it never
  decodes to samples. Per-sample work (a real transcode) is the job of a future transform node backed
  by ffmpeg, not managed code.
- **Edges are addressable.** A `--from` / `--to` spec is either a bare keyword/path (`out.ivf`,
  `play`, `null`, `-`) or `scheme:rest` (`whep:https://host/whep`). Adding a transport edge is one new
  case in the edge factory and nothing else.

Edges:

| Direction | Edge | Notes |
|-----------|------|-------|
| `--from`  | `testpattern` | A generated video pattern **+ music** (video codec via `--video-codec`: h264 default / vp8 / vp9 / h265 / av1; audio via `--audio-codec`: opus default / pcmu / pcma), so it can feed a `whip:` sink with audio and video. `--fps` sets the video rate. |
| `--from`  | `testcard` | A 640x480 test card **+ music**, for judging a stream by eye: colour bars, a grey ramp, a dial that steps once per frame, a millisecond clock and a frame counter. VP8 by default, and VP8, VP9 and AV1 use the library's own encoders, so it needs no ffmpeg; `--video-codec h264` or `h265` does. Otherwise as for `testpattern`. |
| `--from`  | `whep:<url>` | A live WebRTC ingress (full ICE/DTLS/SRTP). `--token` sets a bearer/stream key. Offers every supported video codec unless `--video-codec` pins one. |
| `--from`  | `sip:<uri>` | Place a SIP call and forward its received audio. It offers **opus first, then a G.711 fallback**, so a modern endpoint is carried in opus end to end and a G.711-only gateway is **auto-transcoded** up to the graph codec (opus by default) — no flag needed either way. `sip:music@iptel.org`, `sips:…` or a bare `user@host`; `-u`/`--password` authenticate. |
| `--from`  | `livekit:<room>` | Subscribe to a LiveKit **room** and emit the received H264 video + OPUS audio. Needs `--url`/`--api-key`/`--api-secret` (or `LIVEKIT_*` env). Mints its own subscribe-only token, so it only needs the room name + creds. Start the publisher first so the track is in the room when this joins. |
| `--from`  | `cloudflare:<sessionId>` | Pull (subscribe to) a **Cloudflare Realtime SFU** session published by the `cloudflare` sink, emitting its received video + audio. The session id is the one the sink printed; the pulled track names are the sink's (`cli-video`/`cli-audio`). Needs `--app-id`/`--token` (or `CLOUDFLARE_APPID`/`CLOUDFLARE_API_TOKEN`). Start the publisher first. |
| `--to`    | *file path* | VP8 written as IVF, H264/H265 as Annex B. |
| `--to`    | `play` | An ffplay window (decode delegated to ffplay). |
| `--to`    | `null` | Discard — exercises the pipeline headlessly and reports throughput. |
| `--to`    | `-` | The video bitstream on stdout (the result JSON then moves to stderr). |
| `--to`    | `-:mkv` | Video **and** audio muxed into a live Matroska stream on stdout, with real timestamps, so a player gets both: `route --from testpattern --to -:mkv \| mpv -`. Repacketised, not transcoded: H264, H265, VP8, VP9 or AV1 video, Opus or G.711 audio. |
| `--to`    | *path*`.mkv` | The same Matroska stream written to a file, e.g. to record a SIP call with its scope video. |
| `--to`    | `whip:<url>` | Publish to a WebRTC (WHIP) endpoint as a send-only audio (`--audio-codec`: opus default / pcmu / pcma) + video (`--video-codec`: h264 default) peer connection. `--token` sets the Authorization. Opus is the default, so endpoints that require it (e.g. Broadcast Box) just work. |
| `--to`    | `web[:port]` | Self-host a **WHEP server + player page** on `http://localhost:<port>` (default 8080) and stream to any browser that opens it. Many tabs can watch at once — each gets its own peer connection fanned from the one graph tee. `--video-codec` video (h264 by default) + `--audio-codec` audio (opus is the most broadly supported). `--token` gates the WHEP endpoint; `--no-open` suppresses the browser auto-launch (also never opened with `--json`). |
| `--to`    | `livekit[:room]` | Publish into a LiveKit **room** (default a random name) as a send-only H264 + OPUS participant. Needs `--url`/`--api-key`/`--api-secret` (or `LIVEKIT_WEBSOCKET_URL`/`LIVEKIT_API_KEY`/`LIVEKIT_API_SECRET`); requires opus, which is the default. The CLI mints its own publisher token locally, so a separate subscriber only needs the same room name + creds. |
| `--to`    | `cloudflare` | Publish into a **Cloudflare Realtime SFU** session as a send-only H264 + `--audio-codec` peer (opus recommended). Needs `--app-id`/`--token` (or `CLOUDFLARE_APPID`/`CLOUDFLARE_API_TOKEN`). Cloudflare allocates the session id, so the sink prints it plus the track names; a subscriber pulls the media by (session id, track name). |
| `--to`    | `sip:<uri>` | **Call a SIP phone** and send it the stream: send-only audio + video, offered in the graph's codecs so the frames relay unchanged. With an opus graph it offers opus, then PCMU/PCMA, and if the phone picks G.711 the sink transcodes to it. Video is the `--video-codec` (h264 by default); a phone with no video gets an audio-only call, unless `--video-codec` was given, which then fails the run. `-u`/`--password` authenticate if challenged. The route ends when the call is hung up (once every sink has ended). Needs the `sip:`/`sips:` scheme: unlike `--from`, a bare `user@host` here is a file name. |

#### Forcing one codec (`--audio-codec` / `--video-codec`)

Each flag takes **exactly one** codec name, matched case-insensitively: `--audio-codec` one of opus
(the default), pcmu, pcma; `--video-codec` one of vp8, vp9, h264, h265, av1. There is no list, no
priority order and no fallback — the point is "use this codec and nothing else", so a codec the far
end will not accept **fails the run** instead of quietly negotiating something else, and an
unrecognised name is an argument error (exit 2) listing the valid values rather than a silent
fall-through to the defaults.

Left out, `--video-codec` leaves each edge on its own default: H264 for a sending edge (VP8 when
the source is `testcard`), every supported codec for a receiving one. It does not apply to a two-way (`--duplex`) route, whose video
is always H264, nor to the H264 `--scope` video.

```bash
# Pin VP9 end to end: a VP9 graph into the browser page, then prove it with the WHEP client.
sipsorcery route --from testpattern --to web:8099 --video-codec vp9 --no-open --duration 30
sipsorcery webrtc whep http://localhost:8099/whep --video-codec vp9 --duration 6 --json

# A codec the other side is not offering fails, which is the whole point.
sipsorcery webrtc whep http://localhost:8099/whep --video-codec h264 --json   # -> HTTP 400, exit 1
```

The receiving `webrtc` verbs take the same two flags to pin what they offer the far side: `webrtc
whep <url> --video-codec vp9` and `webrtc whip-server --video-codec vp9`. The publishing verbs
(`webrtc whip`, `webrtc loopback`, `webrtc video-bench`) already force a single send codec with
`--codec`, which also answers to `--video-codec`.

#### The `--scope` audio-scope video

With a `sip:` source, `--scope` adds a second video track that is a live **visualisation of the call
audio**, sized with `--scope-size WxH` (even sides, default 640x360). `--scope-mode` picks the picture:

| Mode | Picture |
|------|---------|
| `waves` (default) | A moving waveform (ffmpeg's `showwaves` filter). |
| `spectrum` | A scrolling frequency spectrum (ffmpeg's `showspectrum` filter). |
| `hilbert` | The **audio scope** from the Softphone and WebRTCAudioScope examples: the call audio's analytic signal (the audio against its Hilbert transform) traced as a curve with fading trails, coloured by frequency. |

The forwarded audio still travels repacketised; the scope is the one transform that decodes to
samples. The H264 encoding is delegated to an external **ffmpeg** process (`libx264`, the same way the
sinks shell out to `ffplay`), which for `waves` and `spectrum` also does the rendering. `hilbert` has
no ffmpeg filter equivalent, so it is drawn in-process by a small software rasteriser and the raw
frames are piped to ffmpeg. ffmpeg must be on the `PATH` or located with `--ffmpeg-path`.

```bash
sipsorcery route --from sip:music@iptel.org --to whip:http://localhost:8080/whip --scope --scope-mode spectrum
sipsorcery route --from sip:music@iptel.org --to web --scope --scope-mode hilbert   # watch the audio scope in a browser
```

#### The `web` sink (watch in a browser)

`--to web` turns the CLI into its own viewer. It binds a local `HttpListener` that serves a small
auto-connecting HTML player at `http://localhost:8080/` (pick another port with `web:9000`) and answers
the browser's WHEP request, streaming the graph's H264 video + audio over WebRTC. Unlike `whip:`, which
dials *out* to a remote endpoint and blocks until connected, this **listens** for viewers — so it never
blocks waiting for one. Open the URL whenever, in as many tabs as you like, each becoming its own peer
connection fanned from the one graph tee. The browser opens for you (suppress with `--no-open`, or
`--json`); the run continues until ctrl-c. The page and the WHEP signalling share one port (`GET /`
serves the player, `POST /whep` does the offer/answer), and it binds localhost only.

```bash
sipsorcery route --from testpattern --to web                 # open http://localhost:8080 and watch
sipsorcery route --from sip:music@iptel.org --to web --scope
```

`--turn` gives the CLI's side of the connection a TURN server, and `--relay-only` makes it the only path, which
tests the relay with real media. The browser connects as normal: it uses the same server's address for STUN and
is not given the credentials. Each viewer's path is printed on stderr when it connects. Add `--insecure` for a
`turns:` server with a self signed certificate.

```bash
sipsorcery route --from testpattern --to web --turn "turn:turn.example.com;user;pass" --relay-only
```

With `--relay-only` and no `--turn`, Cloudflare TURN is used. The key comes from the `CLOUDFLARE_TURN_KEY_ID` and
`CLOUDFLARE_API_TOKEN` environment variables (`--token` is not used for it, as on `route` that is the stream's
token), and `--turn-transport` picks `tls` (the default), `udp` or `tcp`.

```bash
sipsorcery route --from testpattern --to web --relay-only
sipsorcery route --from testpattern --to web --relay-only --turn-transport udp
```

#### The `sip:` sink (watch on a SIP phone)

`--to sip:<uri>` places a SIP call and sends the stream down it, so any SIP phone can be the viewer. The
[Softphone v2](../Softphone/desktop/README.md) suits it: started with `--auto-answer`
it takes the call, shows the video and plays the audio, and its diagnostics panel (F12) adds what the
browser page doesn't have: *Call details* (the codecs, resolution and encryption the call agreed),
*Call quality* (the loss, jitter and frame rate of what it receives) and *Network*, whose sliders drop a
share of the packets to see how the stream copes.

```bash
Softphone.exe --port 5080 --profile view --auto-answer      # in src/Softphone/desktop: dotnet run -- --port 5080 ...
sipsorcery route --from testpattern --to sip:view@127.0.0.1:5080
sipsorcery route --from testpattern --to sip:view@127.0.0.1:5080 --to sip:view@127.0.0.1:5080   # two calls at once: it takes both
sipsorcery route --from whep:https://b.siobud.com/api/whep --token key --to sip:view@127.0.0.1:5080 --video-codec h264
sipsorcery route --from testpattern --to sip:1001@pbx.example.com -u 1000 --password secret   # through a PBX
```

The call is offered send-only, in the graph's codecs, so nothing is transcoded unless the phone only takes
G.711 audio. The softphone takes H264 and VP8 video. A receiving source (`whep:`, `livekit:`, `cloudflare:`)
that was free to take any codec may get one the call didn't agree; the sink then says so and sends only
audio, and pinning the codec with `--video-codec` fixes it. The route runs until ctrl-c or `--duration`,
or until the phone hangs up (with several `sip:` sinks, until they all have). Media is plain RTP: no SRTP.

#### The `browser` source (Chrome as the publisher)

`--from browser` is the mirror of the `web` sink: instead of the CLI streaming *to* a browser, a
browser tab publishes *into* the graph. It binds a local `HttpListener` that serves the same canvas
test-pattern page `webrtc browser-test` uses (`GET /` the page, `POST /whip` the offer/answer, one
port, localhost only — pick another with `browser:9000`), and emits each depacketised frame into the
graph. Like the `web` sink it **listens** rather than dialling out, but unlike it `StartAsync` waits
for a tab to actually connect (bounded by `--timeout`), so a Matroska sink does not write a container
header for a stream that may never arrive. Pass `--open` to launch the tab instead of opening the
printed URL by hand.

What makes it worth having over `testpattern`: the frames entering the graph were packetised by
**libwebrtc**, not by us. Anything downstream is therefore carrying real external RTP that our
depacketisers reassembled, so it doubles as an interop check on whatever path you point it at.

```bash
# Watch Chrome's feed live in a player, via a Matroska stream on stdout.
sipsorcery route --from browser --to -:mkv | mpv -
sipsorcery route --from browser --to -:mkv | ffplay -i -
# From a source checkout use the built exe, or `dotnet run --no-launch-profile`: plain `dotnet run`
# prints "Using launch settings from ..." to STDOUT, which corrupts the head of the Matroska stream
# and the player then fails to detect a container.

# Record it, or forward it on with no transcode.
sipsorcery route --from browser --to chrome.mkv -d 30
sipsorcery route --from browser --to whip:http://localhost:8081/whip

# Pin the codec on BOTH ends (our answer offers only it, the page pins it with setCodecPreferences)
# and set the canvas size; the frame rate comes from --fps.
sipsorcery route --from browser:8090 --to -:mkv --video-codec h264 --browser-size 1280x720
```

Video only: the page publishes a canvas capture and no audio track, so no audio is negotiated and
none is carried. A Matroska sink handles a video-only stream, which is what makes the pipe work.
Keep the tab visible — a background tab throttles its timers and collapses the frame rate. One
session at a time: a second tab is refused while a live session is carrying media, but a reload after
the previous tab went away takes over cleanly.

The `livekit:` and `cloudflare:` **source and sink** are both wired — publish into a room / SFU session,
and subscribe to (pull) one — so running the two in separate processes is a full round trip
(`route --from testpattern --to cloudflare` in one, `route --from cloudflare:<id> --to web` in another).
`sip:` is a sink as well as a source, so a call can be fed from any source as well as forwarded to any
sink: `route --from livekit:demo-room --to sip:bob@pbx.example.com` puts a LiveKit room on a phone, and
`route --from sip:music@iptel.org --to sip:bob@pbx.example.com` relays one call's audio into another.

### Two-way routes

A route is **one-way** by default — `--from` → `--to`. A conversation is **duplex**, so a route can also
run **both ways** between exactly two endpoints (`--from` → `--to` *and* `--to` → `--from`):

- **`--duplex`** asks for it, e.g. a phone call: `route --from term --to sip:alice@example.com --duplex`.
- It is **automatic when either end is an agent** (`openai` or `agent`), since an agent that cannot hear
  is useless: `route --from web --to agent` needs no flag.

One-way is the default so that a **microphone** (`term`, `web`) is only ever opened for a route that is
clearly a conversation: `route --from sip:music@iptel.org --to term` just plays the call, and never sends
your microphone to it. The two endpoints are order-agnostic — `--from web --to agent` and
`--from agent --to web` are the same. A two-way route always uses Opus, takes a single `--to`, and has no
`--scope`.

Two-way endpoints:

| Endpoint | Role |
|----------|------|
| `web`   | A browser as a **microphone + speaker** over one send/recv Opus peer connection (self-hosts the page on `--port`, default 8080, and **opens it automatically** — suppress with `--no-open`, also never opened with `--json`). When the other side is an agent, the live **conversation transcript is logged to the browser console** (`[you] …` / `[ai] …`) over a data channel. |
| `term`  | The **terminal** as microphone + speaker: the microphone is captured by an **ffmpeg** process (DirectShow on Windows, the first audio device unless `--mic` names one; avfoundation on macOS; PulseAudio on Linux) and what the other side sends back (an agent's voice and, with `--avatar`, its face) is written to **stdout as Matroska**, for a player to show: `route --from term --to openai --avatar \| mpv --vo=tct -`. The agent's bursty speech is paced into a continuous audio track (silence in the gaps) so the player keeps sound and picture in sync. There is **no echo cancellation**, so use headphones or the agent hears itself. With `dotnet run`, add `--no-launch-profile` so nothing but the Matroska stream reaches stdout. |
| `agent` | A locally-assembled **voice agent**: **Azure speech-to-text → LLM → Azure text-to-speech**, with a Max Headroom persona by default. You speak, it listens, thinks and replies. It is **half duplex**: it stops listening while it speaks (and for a moment after), so its own voice leaking back isn't taken for yours, and it can't be interrupted. |
| `openai` | A voice agent backed by the **OpenAI Realtime API** — OpenAI does the listening, thinking and speaking in one hop. Full duplex: talk over it and it stops. Needs an OpenAI key (`--api-key` or `OPENAI_API_KEY`); `--voice` picks a Realtime voice (marin, alloy, verse, …), `--persona` sets the system prompt. |
| `sip:<uri>` | A **SIP call** as a full-duplex peer — place a call to `sip:user@host` (or a bare `user@host`) and bridge the caller to the other side, so a **phone can talk to a voice agent**. The G.711 call is transcoded to/from 48 kHz Opus at the boundary (audio is cheap to transcode in managed code), so it drops in against `web`, `agent` or `openai`. `--username`/`--password` authenticate if challenged. With `--avatar` the call becomes a **video call** (a send-only H264 m-line carrying the agent's face); a phone that can't do video just declines it and the call stays audio-only. |

```bash
# Set the agent's credentials (or pass --azure-key/--azure-region/--llm), then:
export AZURE_SPEECH_KEY=…  AZURE_SPEECH_REGION=westeurope
export LLM_ENDPOINT=http://localhost:11434/v1/chat/completions  LLM_MODEL=llama3.2   # e.g. Ollama
sipsorcery route --from web --to agent
```

Open the page, grant the microphone, and **talk to Max**. He waits for you to finish, answers, and
listens again (half duplex: he can't be interrupted). `--voice`, `--persona`, `--greeting` (said word for
word), `--llm`/`--llm-model`/`--api-key` tune it; without an `--llm` the agent just repeats what it heard.
If the LLM fails mid-call the agent ends the route rather than falling back to repeating.

Or talk to an **OpenAI Realtime** agent instead — same browser, no Azure or local LLM, OpenAI does the
whole listen→think→speak in one hop, and you can interrupt it:

```bash
export OPENAI_API_KEY=sk-…
sipsorcery route --from web --to openai                                 # talk to OpenAI Realtime
sipsorcery route --from web --to openai --voice verse --persona "You are a terse pirate."
```

Both agents run on the [SIPSorcery.RealtimeAgents](../RealtimeAgents) `AgentSession`, which paces the
agent's speech, keeps the transcript and drives the avatar's mouth.

Add **`--avatar`** to put a lip-synced **video face** on the voice — the browser then shows his face
alongside the audio, on either agent. Every face's mouth follows the agent's actual voice:

| `--avatar` | Face |
|------------|------|
| *(no name)* or `wav2lip` | The default: the **photoreal Max Headroom head** from the [maxheadroom](https://github.com/sipsorcery/maxheadroom) repo. The **Wav2Lip** model animates the mouth from the agent's voice, run in-process with onnxruntime on the GPU via **DirectML** (~25fps; CPU fallback). Windows only, and it needs the model and persona files, which are not bundled (Wav2Lip is licensed for non-commercial use). They are looked for in `WAV2LIP_DIR` (default `C:\tools\wav2lip`): the model at `wav2lip-onnx\checkpoints\wav2lip_gan.onnx` or `wav2lip.onnx` (else `WAV2LIP_ONNX`), the persona at `persona.jpg/.png/.webp` (else `NEURAL_PERSONA`) and its matte at `persona_alpha.png` (else `NEURAL_MATTE`). If it cannot run, a plain `--avatar` falls back to `max` with a warning; `--avatar wav2lip` reports why instead. |
| `max` | The **SkiaSharp cartoon** Max Headroom, drawn in-process with no extra files. Its mouth shape follows the loudness of the speech. |
| `cartoon` | A plain flat **cartoon face**, also drawn in-process. |
| `meter` | A **voice meter**: bars that move with the speech. Handy for checking the video path. |
| *a `.vrm`, `.glb` or `.gltf` path* | A **3D model**, rendered in-process; a VRM or a glTF with mouth morph targets moves its lips. |

```bash
sipsorcery route --from web --to openai --avatar                       # the photoreal Wav2Lip head
sipsorcery route --from web --to agent  --avatar max                   # the Max Headroom cartoon
sipsorcery route --from web --to openai --avatar ./alice.vrm           # a VRM model
```

Either agent also answers the **phone**: a `sip:<uri>` peer places a SIP call and bridges the caller to
the other side, so someone on a handset can speak to the agent. The endpoints are symmetric, so the
agent can be on either side:

```bash
sipsorcery route --from sip:alice@example.com --to agent          # call alice, bridge her to the Azure agent
sipsorcery route --from sip:alice@example.com --to openai         # ...or to the OpenAI Realtime agent
sipsorcery route --from sip:1001@pbx.local --to agent --username 1000 --password secret   # authenticate the call
```

The SIP leg is **G.711** (8 kHz); every other endpoint speaks **48 kHz Opus**, so this peer transcodes
G.711 ↔ Opus at its boundary (audio is light enough to transcode in managed code — only video is
delegated to ffmpeg). The agent greets the moment the call is answered.

Adding **`--avatar`** turns it into a **video call**: the SIP leg offers a send-only H264 m-line and the
agent's lip-synced face is sent down it, so a **video softphone** (Linphone, Zoiper, …) shows the avatar
while you talk to it — the same `--avatar` that paints the face in the browser, no extra flag:

```bash
sipsorcery route --from sip:alice@example.com --to agent  --avatar        # Azure agent, on the phone
sipsorcery route --from sip:alice@example.com --to openai --avatar max    # OpenAI agent as the cartoon, on the phone
```

An audio-only phone simply rejects the video m-line and the call carries on as audio.

## SDP offer/answer

`sdp explain` shows what SIPSorcery makes of an SDP, offline. It sets the far end's offer on a real
session made from a **profile** (an `RTPSession` for SIP, an `RTCPeerConnection` for WebRTC, bound to
loopback, so nothing is sent), answers it, and prints what came of it: the result and each m-line's
decision, our answer, the state each stream is left in (agreed formats, the one we send, telephone
events, security, where media goes, header extensions, SSRCs), and the standards checks on both sides'
SDPs. It's the form the SDP negotiation golden tests write, and the tests check `sdp explain` gives
their transcripts for their corpus.

```bash
sipsorcery sdp explain offer.sdp --profile sip-audio                   # what a SIP audio session makes of it
sipsorcery sdp explain offer.sdp reoffer.sdp --profile webrtc-av --json
sipsorcery sdp explain --profile my-session.json < issue-2112.txt      # a SIP message or log pasted from an issue
sipsorcery sdp explain answer.sdp --we-offer --profile webrtc-av       # our offer, and their answer to it
sipsorcery sdp profiles                                                # the presets
sipsorcery sdp profiles sip-audio-sdes > my-session.json               # a preset as JSON, to change
```

- **Input.** Files in order, or stdin (none, or `-`). A text can hold more than one SDP, each starting
  at its `v=0` line: the first is their offer and the rest are their re-offers, each answered in turn.
  Lines before the first `v=0`, a SIP message's headers say, are left out with a note on stderr.
- **Profile.** A preset or a JSON file of the same shape. Without one, `webrtc-av` for an SDP with DTLS
  and `sip-av` for one without. A profile file:

  ```jsonc
  {
    "session": "sip",               // or "webrtc"
    "sdes": "optional",             // sip: "required" or "optional" SDES-SRTP; leave out for plain RTP
    "rtcpMux": true,                // sip: RTP and RTCP on one port
    "bundle": false,                // sip: every stream on one port
    "tracks": [
      { "kind": "audio", "direction": "sendrecv", "formats": [ "111 OPUS/48000/2 useinbandfec=1", "0 PCMU/8000" ] },
      { "kind": "video", "formats": [ "96 VP8/90000" ] }
    ]
  }
  ```

  A format is `<payload type> <name>/<clock>[/<channels>] [<fmtp>]`. A WebRTC profile has
  `"bundlePolicy"` (`balanced`, `max-compat` or `max-bundle`) and `"dataChannel": true` instead.
- **Marks.** A standards check that finds a conflict prints `standards:` with the RFC section, and
  the transcript's `no conflict found` otherwise. Checks on our SDP are numbered by the
  [SDP refactor's](../../docs/sdp-negotiation-refactor.md) conflicts (S1–S19) or `new`; the same checks
  on the far end's answers and re-offers are marked `theirs`.
- **Exit.** 0 when every description was accepted with no mark, 1 when one was refused or a mark was
  found, 2 for no SDP, a file that can't be read, or a profile that isn't one.

### The SDP inspector page

`sdp explain --trace` writes what it did as a **trace**, JSON lines: each description, the library's
decision for each m-line, the state the streams were left in, and the marks. `sdp view` shows a trace
in a page in the browser, as four lanes: our SDP, our streams, their streams and their SDP, with an
arrow between each pair of streams for the way its media goes and the format sent.

```bash
sipsorcery sdp explain offer.sdp hold.sdp resume.sdp --profile sip-av --trace call.jsonl
sipsorcery sdp view call.jsonl                                         # serves the page, and opens it
sipsorcery sdp explain offer.sdp --profile webrtc-av --open            # both at once, with no file
```

- **The timelines**, one under each side, step through that side's SDPs, and yellow is for what the step
  changed. **Linked**, the two go together, the offer and then its answer. Unlinked, a side goes by
  itself, and the arrows are gone until **Apply** says what the two SDPs come to together.
- **Edit** makes one side's SDP yours to change, and locks its timeline until **Reset** puts back the
  one in the trace. By each SDP's title is whether it's valid as an SDP, checked in the page as you type.
  **Apply** has the CLI set the two on a session with our side's streams, so the arrows, and the box
  over Link, are what SIPSorcery makes of them. Nothing on the page changes a live lab's sessions.
- **The box** has why a description was refused, or the standards checks' marks.
- **Explain** says what an SDP has in plain English, the things that are easy to miss first, such as
  header extensions: as a summary or between the SDP's lines, and **Explain both** puts the two sides
  together.
- **Details** has the rest of the trace: a grid of each stream after each exchange (⇄ both ways, → we
  send only, ← we receive only, ◦ neither, ✕ rejected, with the format sent and a dot where it changed),
  and the picked cell's state, SDP, decision and header extensions.
- **Redacted.** A trace is redacted unless `--unredacted` is given, so it can go into a public issue:
  addresses become documentation addresses (192.0.2.N and so on, the same one for the same address
  throughout), and ICE credentials, fingerprints, SDES keys and CNAMEs become stand-ins of the same
  shape. A redacted SDP still explains as the original did.
- **The page** is served on `http://localhost:8090/` (`--port` for another) until Ctrl+C, from files
  in the CLI: it loads nothing from anywhere else. `--no-open` serves it without opening a browser.
  The page's Open trace button and Save trace link open and save trace files, so a trace from an
  issue can be looked at with any `sdp view`.
- **Exit.** `sdp view` exits 2 for a file that isn't a trace, and 4 when the port is in use.

### The SDP lab

`sdp lab` runs a session made from a profile against a far end, live, in the same page: each exchange
appears as it happens, and the controls over the lanes (**Hide controls** puts them away) change the
session to start the next. The lab's log is in Details, and so are State and Extensions below.

```bash
sipsorcery sdp lab --loopback --profile webrtc-av --peer-profile webrtc-audio   # two sessions in this process
sipsorcery sdp lab --sip 1000@pbx.example.com --profile sip-av -u 1000 --password secret
sipsorcery sdp lab --sip --listen 5080 --profile sip-audio-sdes                  # waits for a call
sipsorcery sdp lab --browser                                                     # a browser on this machine
sipsorcery sdp lab --whip                                                        # OBS, ffmpeg or GStreamer
sipsorcery sdp lab --loopback --trace lab.jsonl                                  # and keeps the trace
```

- **Loopback** passes the SDP between our session and another made from `--peer-profile` (the same
  kind of session; `--profile`'s by default). Either side can offer, hold, resume, stop and start a
  stream, set its direction, put a codec first, add or remove a track, restart ICE, add a data channel
  or roll back (WebRTC). Each stream has its own controls, under its name.
  With **Hold before sending** each offer and answer waits once it's set: edit it by hand and send
  it (the trace notes the edit, with the checks on what was sent), or hold both sides' offers and
  send them for glare. The other session's view of each stream is under *Their session* in State.
  Two copies of the library agree on their shared mistakes, so loopback is for trying sequences.
- **SIP** calls the URI, or waits for a call on `--listen`'s port (5060 by default, UDP and TCP) and
  answers the first. The profile is a sip one. The controls are hold, resume, a re-INVITE, add or remove
  video, a direction for the next offer, and hang up; each description's source is the SIP message it
  came in. There's no control yet for a re-INVITE without an offer, or for an UPDATE: when the far end
  sends one it's answered, and the trace says so.
- **Browser** has a browser's own `RTCPeerConnection` as the far end. The controls link to the peer
  page (`http://localhost:8090/peer.html`): open it in the browser to test, Chrome, Edge, Firefox or
  Safari, in a window of its own, as a browser slows a tab that isn't showing. It sends a tone and a
  canvas, asks for no camera or microphone, and plays nothing. Either side can offer. The two sides
  have the same controls, as in loopback, and the browser's are on both pages. **Stop it** sets a
  stream's direction to `inactive` and **Start it again** sets it back, and **Remove its track** is
  `removeTrack`, which leaves the stream receiving, each with the next offer or answer. Three are only
  the browser's, as SIPSorcery has no call for them: **Send no track** (`replaceTrack`), **Turn its
  encoding off** (`setParameters`), and **Remove it**, `RTCRtpTransceiver.stop()`, which is for good.
  If that's the first stream the browser makes a new connection for the rest, which its SDP doesn't
  say, and our session takes the old one closing for the browser hanging up. The box says that's
  why the call ended. State puts what the
  browser says of each stream, from its transceivers, `getParameters()` and `getStats()`, beside ours,
  and Extensions has the header extension IDs it sends and reads. **Hold before sending** is as in
  loopback; when offers cross, the browser is the polite side and takes ours.
- **WHIP** answers a WHIP client's offer (RFC 9725) at `http://localhost:8090/whip`:

  ```bash
  ffmpeg -re -f lavfi -i testsrc=size=640x360:rate=25 -f lavfi -i sine=frequency=440 -pix_fmt yuv420p \
    -c:v libx264 -profile:v baseline -bf 0 -g 50 -c:a libopus -ar 48000 -ac 2 -f whip http://localhost:8090/whip
  ```

  WHIP has the one exchange, so our side's tracks, directions and codecs are set before it. A second
  client gets a 409 while the first is connected. The media is received and dropped.
- **The packets.** Our side, and the other one in loopback, sends a quiet 440 Hz tone on each audio
  stream and a test card on each video stream, in the format agreed (VP8, VP9 or AV1 for video: the
  lab can't encode H.264 or H.265, and the page says so). What's received is counted and dropped. An
  arrow shows what its packets are doing, theirs on the left half and ours on the right: solid when they're
  going, hollow when they were agreed and there are none, and red when they weren't agreed or are no use.
  The box says what's wrong: a far end that goes on sending through a hold, a payload type or a header
  extension ID that wasn't agreed, packets that can't be decrypted, five seconds of silence, or a browser
  whose own view differs. Packets in the first three seconds after an exchange can be left over from the
  one before, and aren't held against it.
- **A browser's page loaded again, or a WHIP client that comes back**, has a new session, and starts a
  new trace: the inspector page starts again with it, so save the one before first, or give `--trace`,
  which writes the second to `lab-2.jsonl` and so on. Both modes are for this machine only, by the name
  `localhost`, not 127.0.0.1. Their profile is a webrtc one, `webrtc-av-opus` by default.
- **The trace** is redacted in the page and in `--trace`'s file unless `--unredacted` is given; an offer
  or answer waiting to be sent is shown as it will be sent. In every mode it also has what changes after
  an exchange: ICE, DTLS and SCTP states, the SSRC received, and the packets counted. The page is on `http://localhost:8090/`
  (`--port`) until Ctrl+C; an action is taken only from the page itself.
- **Exit.** 2 for options that don't go together or a profile that isn't one, 4 when the page's port or
  the SIP port is in use.

## Exit codes

| Code | Meaning |
|------|---------|
| 0 | Success. |
| 1 | Ran but did not achieve its goal (e.g. an error SIP response, or connected but no media flowed). |
| 2 | Invalid argument or option. |
| 3 | Timed out. |
| 4 | Transport/network error (DNS, connect, TLS, socket send). |

## Status

Early preview. The diagnostics verbs cover SIP (OPTIONS, calls, registration, load, transfer), WebRTC
(WHEP, WHIP publish, WHIP server, loopback, browser interop test, echo test peers, video send benchmark)
and STUN/TURN/ICE
connectivity checks, including Cloudflare TURN. SIP DNS resolution and further verbs are planned.

Early. The `route` engine carries audio and video over a single source → N sinks (a free tee), with
`whep:`/`browser`/`sip:`/`livekit:`/`cloudflare:` sources, `whip:`/`web`/`livekit:`/`cloudflare`/`sip:` sinks and an
ffmpeg-backed audio-scope transform wired in. Two-way routes (`--duplex`, automatic with an agent) add the duplex
case, with `web`, `term`, a local Azure voice `agent`, an `openai` Realtime agent and a `sip:` phone peer (transcoded G.711 ↔ Opus)
as the endpoints, the agents each with an optional lip-synced `--avatar`. Streaming verbs default to
`-d 0` (run until ctrl-c); pass a positive `--duration` for a fixed window. Fan-in, richer transforms,
the remaining transport edges, external avatars, and the authoring layers above the graph
(declarative routing, scripted policies, an external control API) are planned. Feedback and issues
welcome on the [SIPSorcery repo](https://github.com/sipsorcery-org/sipsorcery).
