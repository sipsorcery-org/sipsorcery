# WebRTC Max Wav2Lip

A demo that streams a **Max Headroom** talking avatar to a WebRTC browser: a photoreal
**Wav2Lip** head driven from a single photo. You **talk to** the avatar with your
microphone: speech-to-text via **Parakeet**, replies from a **LLamaSharp** LLM and speech by
**sherpa-onnx** (Piper voices), all in process. The Say box makes him say something
verbatim. The whole stack runs offline inside one .NET process, so the avatar containerises
and deploys as a single service.

Wav2Lip is the most involved avatar in these examples (an ONNX model, a mel front-end, a
photo with its matte and geometry, two onnxruntimes side by side), so it has this demo to
itself. For Max as a **cartoon**, with **ElevenLabs** and **OpenAI** in the cloud and no
models to download, see [WebRTCMaxCartoon](../WebRTCMaxCartoon).

It's built on the [SIPSorcery.RealtimeAgents](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents)
library: each call is an `AgentSession` on a `PeerConnectionMediaStream`, and the engines
come from its companion packages. The session does the listening, the replies, barge-in
(talk over him and he stops) and the playout; this app picks the engines and the avatar,
and serves the page.

```
 mic (browser) ─► WebRTC audio ─► PeerConnectionMediaStream ─► AgentSession
                                                                 │
              speech recognition ─► LLM ─► voice (sentence by sentence)
                                                                 │
               WebRTC audio ◄─ the voice, paced in real time  ◄──┤
                                                                 │
               WebRTC video ◄─ H264 ◄─ the avatar ◄─ PushAudio ◄─┘
                                       (the Wav2Lip head)
```

The session drives the avatar through the library's **`IAvatarRenderer`** (BeginSpeech /
PushAudio / EndSpeech / AbortSpeech). The avatar is the **fully in-process** Wav2Lip head
(photoreal Wav2Lip via onnxruntime + SkiaSharp), `Wav2LipAvatarRenderer`, in Max's look
(`MaxWav2LipAvatarRenderer`). It's built on the library's `AvatarRendererBase`, which runs
its frame timer and encoding.

With Wav2Lip + sherpa-onnx TTS/STT + LLamaSharp, **every dependency runs in-process**:
deployment is `dotnet publish` plus model files on disk — no Python, no venvs, no servers.

## Pieces

| File | Role |
|------|------|
| `Program.cs` | ASP.NET host: `/offer` (send/recv WebRTC), `/say`, `/events`, `/diagnostics`. Loads the engines once, then gives each call an `AgentSession` with Max's instructions, greeting and avatar. |
| `AppDiagnostics.cs` | The parts of `GET /diagnostics` any of the demos would report the same way: an engine that's loading or off, the call, and the runtime. `Program.Diagnostics` adds the engines. No keys, and no STUN or endpoint credentials, go in it. |
| `EchoChatClient.cs` | The stand-in `IChatClient` when no LLM is configured: Max repeats what you say. |
| `wwwroot/index.html` | Browser client: connect (captures the mic), a mic mute toggle, the Say box, a notice above the video when the speech recognition, model or voice is missing (from `/diagnostics`), with the controls that need it turned off, a speech log fed by `/events`, and a **Diagnostics** panel fed by `/diagnostics`: the avatar, video encoder, speech recognition, model and voice in use, the call and the runtime. |
| `MaxWav2LipAvatarRenderer.cs` | Max's look on the Wav2Lip head: his persona, matte, face box and eyes (`WAV2LIP_ONNX`, `NEURAL_*`), the animated background, his head jerks and zoom, and the VHS grade. |
| `Wav2LipAvatarRenderer.cs` | The photoreal talking head, fully **in-process**: Wav2Lip via onnxruntime (DirectML/CPU), the validated `MelSpectrogram` front-end, SkiaSharp compositing and blinks, with hooks (`DrawBackground`, `FigureTransform`, `ToBgr`) for the look. No Python, no sidecar. It buffers the voice and paces the mouth itself. |
| `Wav2LipAvatarOptions.cs` | What the head is made from: the model, the photo, the face's box and eyes in it, and the matte. |
| `MelSpectrogram.cs` | C# port of Wav2Lip's librosa mel front-end, validated against the Python output to ~1e-6 with `--mel-test`. |
| `download-models.ps1` | Downloads the voice, the speech recognition and the LLM into the conventional folders, skipping what's there, and says what else is still needed. |

The engines are the library's packages: `SIPSorcery.RealtimeAgents.Sherpa` (the Piper voice
and Parakeet or Whisper recognition) and `SIPSorcery.RealtimeAgents.LlamaSharp` (a GGUF model
as an `IChatClient`).

## Everything in-process

The app runs its whole AI stack **inside the one .NET process** — speech-to-text
(sherpa-onnx running Parakeet), text-to-speech (sherpa-onnx running Piper voices), the
LLM (LLamaSharp) and the photoreal Wav2Lip avatar (onnxruntime + SkiaSharp). There is
nothing to install beyond the .NET
SDK: every dependency is a NuGet package, and the models are plain files. Each engine
looks in a conventional folder and activates automatically when its files are present,
so after the one-time downloads below **no environment variables are needed** — just
`dotnet run`.

One-time model downloads (~4.2 GB total). The script does steps 1, 1b and 2 below and
skips what's already there; it then checks for step 3's files and says where to get any
that are missing:

```powershell
.\download-models.ps1               # into C:\tools
.\download-models.ps1 -Root D:\models -WhatIf   # another root; -WhatIf shows what it would do
```

Or by hand:

```powershell
# 1. TTS voice (sherpa-onnx runs Piper voices natively; pick any vits-piper-* voice).
New-Item -ItemType Directory -Force C:\tools\sherpa-tts | Out-Null
Invoke-WebRequest -Uri "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-en_US-ryan-high.tar.bz2" -OutFile C:\tools\sherpa-tts\voice.tar.bz2
tar -xjf C:\tools\sherpa-tts\voice.tar.bz2 -C C:\tools\sherpa-tts; Remove-Item C:\tools\sherpa-tts\voice.tar.bz2

# 1b. STT model (needed for the avatar to LISTEN). Parakeet tdt 0.6b is the top open
#     English model on ASR leaderboards; the model family (NeMo transducer vs Whisper
#     export) is auto-detected from the folder contents, so any model from the sherpa-onnx
#     asr-models release works - e.g. sherpa-onnx-whisper-base.en is smaller/faster.
New-Item -ItemType Directory -Force C:\tools\sherpa-stt | Out-Null
Invoke-WebRequest -Uri "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2" -OutFile C:\tools\sherpa-stt\model.tar.bz2
tar -xjf C:\tools\sherpa-stt\model.tar.bz2 -C C:\tools\sherpa-stt; Remove-Item C:\tools\sherpa-stt\model.tar.bz2

# 2. LLM (any chat-tuned GGUF dropped in C:\tools\llm is picked up automatically).
New-Item -ItemType Directory -Force C:\tools\llm | Out-Null
Invoke-WebRequest -Uri "https://huggingface.co/bartowski/Llama-3.2-3B-Instruct-GGUF/resolve/main/Llama-3.2-3B-Instruct-Q4_K_M.gguf" -OutFile C:\tools\llm\Llama-3.2-3B-Instruct-Q4_K_M.gguf

# 3. Avatar model + persona. The Wav2Lip ONNX checkpoint is distributed via Google Drive
#    (https://github.com/instant-high/wav2lip-onnx links it) - download checkpoints.zip in
#    a browser and extract wav2lip_gan.onnx to:
#        C:\tools\wav2lip\wav2lip-onnx\checkpoints\wav2lip_gan.onnx
#    Then drop a front-facing face photo as C:\tools\wav2lip\persona.jpg (.png/.webp fine)
#    and its figure matte as C:\tools\wav2lip\persona_alpha.png (below).
```

**Changing the persona** needs two one-time artefacts alongside the photo:

- a **figure matte** (`persona_alpha.png`, grayscale, figure = white) — generate it with
  [rembg](https://github.com/danielgatis/rembg) in a throwaway Python env (the app itself
  never runs Python; this is an offline asset-prep step, like exporting a texture):

  ```powershell
  py -3.11 -m venv C:\tools\rembg-venv
  C:\tools\rembg-venv\Scripts\pip install "rembg[cpu]" pillow
  C:\tools\rembg-venv\Scripts\python -c "from rembg import remove, new_session; from PIL import Image; import numpy as np; s=new_session('u2net_human_seg'); a=np.array(remove(Image.open(r'C:\tools\wav2lip\persona.jpg').convert('RGB'), session=s).split()[-1]); Image.fromarray(a).resize((640,480)).save(r'C:\tools\wav2lip\persona_alpha.png')"
  ```
  The figure must be **white on black**; if your tool emits the opposite (dark figure on a
  light background) the head shows the background through a transparent hole. The renderer
  auto-detects and flips an inverted matte (logging a warning), but regenerating it the right
  way round is cleaner.

- the **face box and eye rects** for the new face: set `NEURAL_FACE_BOX=y1,y2,x1,x2` and
  `NEURAL_EYES=x,y,w,h` (coordinates at 640x480 — eyeball them in any image editor). The
  baked defaults match the bundled Max persona.

Sanity-check each engine without a browser: `dotnet run -- --tts-test "hi"` (the
sherpa voice, to `tts_test.wav`), `-- --stt-test "hi"` (a sherpa TTS→STT round trip),
`-- --llm-test "hi"`, `-- --avatar-test <raw-16kHz-pcm> <out-dir>`.

| Engine | Conventional path (auto-detected) | Override |
|---|---|---|
| TTS | `C:\tools\sherpa-tts\vits-piper-en_US-ryan-high` | `SHERPA_MODEL_DIR` |
| STT | first model folder under `C:\tools\sherpa-stt` | `SHERPA_STT_DIR` (+ `SHERPA_STT_PROVIDER`) |
| LLM | first `*.gguf` in `C:\tools\llm` | `LLM_GGUF` (+ `LLM_GPU_LAYERS`) |
| Avatar folder | `C:\tools\wav2lip` (the model, persona and matte below) | `WAV2LIP_DIR` |
| Avatar model | `<avatar folder>\wav2lip-onnx\checkpoints\wav2lip_gan.onnx` | `WAV2LIP_ONNX` |
| Persona / matte | `<avatar folder>\persona.{jpg,png,webp}` / `persona_alpha.png` | `NEURAL_PERSONA` / `NEURAL_MATTE` |
| Face box / eyes | baked defaults for the bundled persona | `NEURAL_FACE_BOX` / `NEURAL_EYES` |

Wav2Lip's model and persona are required: without them the app logs where it looked and
stops. A missing speech or LLM model is not: Max then speaks without listening, or repeats
what you say. To GPU-offload the LLM, add a LLamaSharp backend package (e.g.
`LLamaSharp.Backend.Vulkan`) and set `LLM_GPU_LAYERS=-1`.

## Run

```powershell
dotnet run
```

Then browse to <https://localhost:5443> (accept the dev cert), click **Connect**
and the avatar should appear and greet you. The browser asks for **microphone**
permission — grant it and just **talk to him**; what you say is recognised and
answered, and both sides appear in the speech log. You can also use the **Say** box to
make him say something verbatim, or **Mute mic** to stop listening. Use a headset
(or rely on the browser's echo cancellation) so he doesn't hear himself.

## Docker

The image publishes the application for Linux x64 and includes its native runtime
dependencies: .NET 8, FFmpeg 8 shared libraries (including the OpenH264 encoder),
SkiaSharp dependencies, the CPU ONNX runtime, sherpa-onnx and the LLamaSharp CPU
backend. Model weights and the Wav2Lip persona are data rather than image layers;
mount them read-only at `/models` so they can be updated without rebuilding a
multi-gigabyte image.

Build from the repository root (the project references other projects in this repo):

```powershell
docker build `
  -f examples/RealtimeAgents/WebRTCMaxWav2Lip/Dockerfile `
  -t sipsorcery/webrtc-max-wav2lip:local .
```

The supplied Compose file maps the conventional `C:\tools` model tree into the
container and configures all of the Linux model paths. The avatar folder is
`WAV2LIP_DIR=/models/wav2lip`, so the persona there can be a `.jpg`, `.png` or `.webp`, as
when the app runs directly. To fill another model root, run `.\download-models.ps1 -Root`
with it and set `MAX_MODELS_ROOT` to match. From this directory:

```powershell
Copy-Item .env.example .env       # optional; edit MAX_MODELS_ROOT for another location
docker compose up --build
```

Open <http://localhost:8080>. As in `WebRTCGetStartedCodecs`, SIPSorcery binds an
OS-selected port and gathers all interface ICE candidates. Compose uses host networking,
which makes the complete ephemeral UDP range available without a fixed WebRTC port, SDP
candidate rewriting, or tens of thousands of Docker NAT mappings. Docker Desktop users
must enable host networking in Docker Desktop settings.

To run without Compose, mount the model root explicitly:

```powershell
docker run --rm --network host `
  --mount type=bind,source=C:\tools,target=/models,readonly `
  sipsorcery/webrtc-max-wav2lip:local
```

The image exposes `/healthz` and has a Docker health check. For access from another
machine, allow the host's ephemeral UDP range and terminate HTTPS in a reverse proxy
(browser microphone access requires a secure context). Internet/NAT deployment will
generally require a STUN/TURN configuration appropriate to that network.

## Notes / next steps

- Wav2Lip needs no visemes or phonemes: its model generates the mouth directly from the
  audio's mel spectrogram.
- The audio track is send/recv. The media stream offers Opus first, then G.711 and G.722,
  so a browser's microphone reaches the recogniser as wideband speech; each engine
  resamples to the rate it needs.
- Each call has its own session, listening to its own microphone; `/say` goes to the most
  recently connected one.
- Everything runs in one process with no cloud dependency. The Linux container uses CPU
  execution for speech, LLM and Wav2Lip; DirectML remains the Windows execution provider.
  Wav2Lip on CPU is functional but may not sustain 25 fps on all hosts.
- sherpa-onnx bundles its own `onnxruntime.dll`, built against a newer onnxruntime than the
  last DirectML build on NuGet, and both packages claim the same file. So the project ships
  the DirectML build as `onnxruntime_directml.dll`, and `Wav2LipAvatarRenderer` binds the
  onnxruntime managed API to it before its first call (see `WebRTCMaxWav2Lip.csproj`).
