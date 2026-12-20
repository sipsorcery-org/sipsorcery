# WebRTC VRM Avatar

A talking 3D avatar, a Virtual Reality Model (**VRM**, see [VRM Consortium](https://vrm-consortium.org/en/)), 
**GLB** or **glTF** model, drawn on the CPU in process by [SIPSorcery.RealtimeAgents.Avatars](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents.Avatars)
and streamed to a browser over **WebRTC**. No GPU, game engine or native library is involved
in the picture: the model is rasterised in managed code and VP9-encoded by vp9.net.

The talking is the same as the Max Headroom demos' ([WebRTCMaxWav2Lip](../WebRTCMaxWav2Lip)
in process, [WebRTCMaxCartoon](../WebRTCMaxCartoon) in the cloud): the
[SIPSorcery.RealtimeAgents](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents) library (an
`AgentSession` per call) and its engine packages (sherpa-onnx speech recognition and voices, an
LLamaSharp LLM, or ElevenLabs in the cloud). You **talk to it**: browser mic → speech-to-text →
LLM → spoken reply, and talking over it stops it to listen.

This example was originally WebRTCGodotAvatar, which rendered a VRM or Live2D avatar in the 
Godot 4.7. gaming engine. That version is in the git history.

## How it works

One ASP.NET process (`Program.cs`):

- Each call is a `PeerConnectionMediaStream` with an `AgentSession` and a `GlbAvatarRenderer` on
  it. The session recognises what the caller says, asks the model, and speaks the reply on the
  audio track (Opus preferred). As the voice plays it goes through the renderer, which moves the
  mouth and puts its frames on the video track.
- The renderer draws 640×480 at 25 fps: skinning, lip sync from the voice's loudness and
  brightness, blinking and breathing, and VRM Animation actions. See the Avatars package's
  README for what it draws and how fast.
- `AvatarCatalog.cs` finds the models. Each loads the first time it's shown and is then shared
  by every call.
- `AgentEngines.cs` loads the engines once, in the background: the voice (one per gender,
  switched with the avatar), speech recognition and the model. The first **Connect** waits for
  them.
- With no model to draw, the Avatars package's voice meter stands in.

```
 browser mic ─▶ STT (Parakeet) ─▶ LLM (Llama) ─▶ TTS (Piper) ─┬─▶ WebRTC audio track
                                                              └─▶ the avatar's mouth
 GlbAvatarRenderer (CPU) ─▶ VP9 (vp9.net) ─▶ WebRTC video track
```

## Models

The `models` folder in the project folder comes with two, ready to use:

- `female/Business-Female-04.vrm`: a realistic business woman, Business Female 04 from
  Microsoft's [Rocketbox](https://github.com/microsoft/Microsoft-Rocketbox) avatar library (MIT
  licence), as converted to VRM 0.x by [Shapeweld](https://shapeweld.com/free-vrm-models/rocketbox-business-female-04).
  It's the one shown first.
- `male/Seed-san.vrm`: the anime-style VRM 1.0 sample from the
  [VRM specification repository](https://github.com/vrm-c/vrm-specification/tree/master/samples/Seed-san)
  (VRM Public License 1.0).

Add your own VRM (0.x or 1.0), GLB or glTF files there, or point `AVATAR_MODELS_DIR` at a folder
of yours. Every model under the folder is found, whatever subfolder it's in, and a `female` or
`male` folder on its path sets its voice:

```
models/
  Alice.vrm             # no gender folder: a female voice
  female/Bella.vrm      # a female voice
  male/Bob.vrm          # a male voice
  vrma/Clapping.vrma    # an action any VRM can play
```

Models exported from **VRoid Studio** work, as do the other Rocketbox avatars converted to VRM
0.x, which load as they are. The mouth moves through the model's vowel
expressions (VRM's `aa`, `ih`, `ou`, `ee`, `oh`) or, failing those, its morph targets of those
names or the VRoid and VRChat ones, and textures must be PNG or baseline JPEG; the Avatars
package's README has the details.

**Actions** are VRM Animation (`.vrma`) clips, from `models/vrma` or `AVATAR_VRMA_DIR`. They're
retargeted onto any VRM; a plain glTF has none.

## Speech and LLM models

The local models go in the conventional folders, as for WebRTCMaxWav2Lip. Each engine is
optional and is used when its files are there:

- `C:\tools\sherpa-tts\vits-piper-en_US-ryan-high`: the male voice.
- `C:\tools\sherpa-tts\vits-piper-en_US-hfc_female-medium`: the female voice (else `amy-medium`,
  `amy-low` or `kathleen-low`; a female avatar with none of them speaks with the male voice).
- `C:\tools\sherpa-stt\<parakeet-or-whisper-model>`: speech recognition (or set `SHERPA_STT_DIR`).
- `C:\tools\llm\*.gguf`: the LLM (e.g. `Llama-3.2-3B-Instruct-Q4_K_M.gguf`, or set `LLM_GGUF`).

Instead of the local engines:

- `ELEVENLABS_API_KEY` (plus optionally `ELEVENLABS_STREAMING=true`, `ELEVENLABS_VOICE_ID_MALE` /
  `_FEMALE`, or `ELEVENLABS_VOICE_ID` for one voice whatever the avatar) puts the voice and speech
  recognition on ElevenLabs. The default voices, Eldrin - Crisp British Baritone and Talia - Warm Soft
  Guide, are Voice Library voices: the API only speaks with them once they're added to the
  account (**My Voices**), and some only on a paid plan. Each voice is checked by saying
  "Hi." (a few characters of credit). If ElevenLabs won't speak with it, one of the account's
  own voices of the avatar's gender that will stands in, and the page says so.
  `ELEVENLABS_BASE_URL` sets another API address.
- `LLM_ENDPOINT` (with `LLM_MODEL` and, for a hosted gateway, `LLM_API_KEY`) uses an
  OpenAI-compatible chat completions URL such as Ollama's
  `http://localhost:11434/v1/chat/completions`, through `Microsoft.Extensions.AI.OpenAI`.

With no voice the avatar is shown but can't talk. With no LLM it repeats what you say.

## Run

```powershell
dotnet run -c Release
```

Release, because the managed rasterizer and encoder are several times slower in a Debug build.
Then browse to <http://localhost:8081>, pick an avatar, click **Connect** and speak. The voice
follows the avatar's gender. The page can also:

- **Switch** the avatar mid-call to the one picked. A model or voice not used before takes a
  second or so to load.
- **Play** one of the avatar's actions. The camera pulls back to the whole body, the clip plays
  once, and the camera comes back in.
- **Say** a line: the avatar says it verbatim.
- Open **Diagnostics** to see what it's running with: the avatar, the video encoder, the speech
  recognition, the model and the voice (which follows the avatar), the call and the runtime.

If there's no speech recognition, model or voice, a notice above the video says which and how
to add it. With no voice, **Say** is turned off; with no voice or no speech recognition, the
page doesn't ask for the microphone.

The page uses `GET /avatars`, `POST /avatar <name>`, `GET /actions`, `POST /action <name>`,
`POST /say <text>` and `GET /diagnostics`, alongside `POST /offer?avatar=<name>` for the call.
The diagnostics (`AppDiagnostics.cs`, and `AgentEngines` for the engines) have no keys or
passwords in them.

## Options

Each option is a command line flag (after `--` with `dotnet run`) or an environment variable.

| Flag | Environment variable | Meaning |
|---|---|---|
| `--models <dir>` | `AVATAR_MODELS_DIR` | Where the models are. `models` in the project folder by default. |
| `--actions <dir>` | `AVATAR_VRMA_DIR` | The `.vrma` clips. A `vrma` folder in the models folder by default. |
| `--avatar <name>` | `AVATAR_MODEL` | The model to start with, by file name. The first by name otherwise. |
| `--gender <male\|female>` | `AVATAR_GENDER` | A voice gender, whatever the avatar. |
| `--voice <name>` | `AVATAR_VOICE` | A sherpa voice folder under `C:\tools\sherpa-tts`, whatever the avatar: the full name or its end (`amy-medium` is `vits-piper-en_US-amy-medium`). |
| | `AVATAR_PERSONA` | The avatar's character; see below. |
| | `STUN_URL` | A STUN or TURN server (`url[;username;password]`), for serving from behind NAT. Set `WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER=true` with it, so the answer carries the candidates. |
| | `SIPSORCERY_LOG_DEBUG` | `1` for debug logging: SIPSorcery's ICE, DTLS and RTP, and the renderer's frame timings every 10 s. |

```powershell
dotnet run -c Release -- --avatar Seed-san --voice amy-medium
```

## The persona

The avatar's character is the LLM's instructions. Change `DEFAULT_PERSONA` in `Program.cs`, or
set it at launch:

```powershell
$env:AVATAR_PERSONA = "You are a laconic film-noir detective. Reply in one terse sentence."
dotnet run -c Release
```
