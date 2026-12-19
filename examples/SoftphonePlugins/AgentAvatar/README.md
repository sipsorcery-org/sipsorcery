# Agent avatar: a SIPSorcery Softphone plugin with a face

A plugin for the [SIPSorcery Softphone](../../../src/Softphone/desktop/README.md): a talking
avatar answers the calls you don't. It greets the caller, listens, answers through a language
model and speaks the reply, and on a video call the caller sees it: a VRM model drawn on the
CPU, its mouth moving with the voice. The caller can talk over it to stop it. The softphone's
call card shows what each side said, with **Take over** to talk to the caller yourself.

It's the [WebRTCVrmAvatar](../../RealtimeAgents/WebRTCVrmAvatar) example on a phone call instead
of a browser: the same [SIPSorcery.RealtimeAgents](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents)
`AgentSession` per call, the same engines (in process, or ElevenLabs and an OpenAI-compatible
model in the cloud), and the same [Avatars](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents.Avatars)
package drawing the face. Nothing native goes into the picture: the model is rasterised in
managed code and encoded by SIPSorcery's own VP8, VP9 and H.264 encoders.

How plugins work, and the pipe's messages: [PLUGINS.md](../../../src/Softphone/desktop/PLUGINS.md).
The [test card](../TestCard) is the smallest plugin with video, and
[OpenAI Realtime](../OpenAIRealtime) a voice agent on a speech-to-speech model.

> `SIPSorcery.H264` is a port of OpenH264 for educational use: H.264 is covered by patents, and
> it's built here from source, never shipped as a package. See its
> [README](../../../src/Codecs/SIPSorcery.H264/README.md) before using it in anything you
> distribute, or leave it out with `--codecs VP8,VP9`.

## The engines

Each is used when its files are there, as for WebRTCVrmAvatar:

- **The voice**: a sherpa-onnx (Piper) voice in `C:\tools\sherpa-tts`, e.g.
  `vits-piper-en_US-ryan-high` for a male avatar or `vits-piper-en_US-hfc_female-medium` (or
  `amy-medium`) for a female one; any other voice there if it hasn't those.
- **Speech recognition**: a sherpa-onnx model (Parakeet or Whisper) in `C:\tools\sherpa-stt`, or
  `SHERPA_STT_DIR`.
- **The model**: `LLM_ENDPOINT`, an OpenAI-compatible chat completions URL such as Ollama's
  `http://localhost:11434/v1/chat/completions` (with `LLM_MODEL` and, for a hosted one,
  `LLM_API_KEY`); else a `.gguf` run in process, `LLM_GGUF` or the first in `C:\tools\llm`
  (e.g. `Llama-3.2-3B-Instruct-Q4_K_M.gguf`; `LLM_GPU_LAYERS` to put layers on a GPU).

Or in the cloud, `ELEVENLABS_API_KEY` puts the voice and speech recognition on ElevenLabs
(`ELEVENLABS_VOICE_ID` for the voice; a Voice Library voice has to be added to the account
first). The voice is checked by saying "Hi." as the plugin starts, and if ElevenLabs won't
speak with it, one of the account's own voices stands in.

With no voice the plugin won't start. With no speech recognition the avatar talks but can't
listen; with no model it repeats what the caller says.

## Running it

1. In the softphone's Settings, under **Plugins**, turn on **Let plugins answer calls for me**.
2. Run the plugin, in Release: the rasteriser and encoders are several times slower in Debug.

   ```
   dotnet run -c Release
   ```

   It loads the avatar and the engines first (a few seconds), then connects.
3. Back in Settings, **Allow** *Agent avatar*. Calls you don't answer in 20 s (you can change
   that there) now go to it, and so can a ringing call: **Send to Agent avatar**.

A video call gets the avatar in VP8, VP9 or H.264, whichever the caller's phone lists first
(the softphone's iPhone app, and many SIP video phones, do only H.264). An audio call gets the
voice alone. The plugin's console says which, and shows the conversation.

While it has a call, the call's card shows whether it's listening, thinking or talking, and
what each side said. Recent keeps how long the call was and the start of what the caller said
(*0:25: "Hi, this is Bob from Bob's Bikes. I'm calling about…"*). A call is cut off after 10
minutes, with a goodbye, unless you say otherwise.

| Option | |
|---|---|
| `--profile <name>` | The softphone profile to answer for (`default` unless the softphone was started with `--profile`). |
| `--avatar <file>` | A `.vrm`, `.glb` or `.gltf` model; `cartoon` for a drawn cartoon face, or `meter` for a voice meter. Seed-san, the VRM specification's sample, by default (WebRTCVrmAvatar's, copied beside the plugin). A `female` or `male` folder on the model's path picks the voice, and `.vrma` actions in a `vrma` folder next to it are loaded: it waves (`greet`) as it answers. |
| `--voice <name>` | A sherpa voice: a folder, or one in `C:\tools\sherpa-tts` by its name or the end of it (`amy-medium`). With ElevenLabs, a voice id. |
| `--instructions <text>`, `--instructions-file <path>` | Who the agent is and what it does on a call. By default it answers for you and takes a message. |
| `--greeting <text>` | What it says when it answers. |
| `--size <width>x<height>` | The video's size, multiples of 16 (640x480). |
| `--fps <n>` | Frames a second (25). |
| `--codecs <list>` | The video codecs it sends, of `VP8`, `VP9` and `H264` (all three). |
| `--max-minutes <n>` | Says goodbye and hangs up after this long (10). |
| `--verbose` | The agent library's own logging: what was heard, the model's timings, the renderer's frame rate. |

For example:

```
dotnet run -c Release -- --avatar cartoon --instructions "You answer the phone for Bob's Bikes. We're open 9 to 5, Monday to Saturday. Take a name and number for repairs."
```

It reconnects by itself when the softphone restarts, and stops with Ctrl+C.

## How it works

The softphone gives a plugin the call's audio as 16-bit PCM at the call's rate (8 kHz for
G.711, 16 kHz for G.722, 48 kHz for Opus) and takes its audio back the same way; it takes the
plugin's video already encoded, in the codec the call agreed, and sends it on as RTP. So an
agent needs only an `IAgentMediaStream` over the pipe:
[`PluginCallMediaStream.cs`](PluginCallMediaStream.cs), about a hundred lines.

- **Up:** the caller's PCM goes to the session, which resamples it for speech recognition and
  works out when they've finished.
- **Down:** the session paces the reply in 20 ms frames at the call's rate, and the softphone
  encodes it. As each frame goes out, the avatar's mouth gets the same audio.
- **Video:** the session puts the avatar on the stream. Its renderer draws 25 frames a second
  and encodes each in the call's codec, and the stream sends each frame with a timestamp moved
  on by the time that really passed. A keyframe goes every 3 s, and whenever the caller's
  phone asks for one (`call-keyframe`) or the softphone couldn't take a frame.
- **Talking over it:** the session stops speaking when the caller starts, and listens.

[`AvatarFace.cs`](AvatarFace.cs) loads the model once, for every call, and gives each video call
a renderer of its own with an encoder in its codec. [`AgentEngines.cs`](AgentEngines.cs) loads
the voice, speech recognition and the model once, before the plugin connects, so a call it takes
is answered straight away; each call gets a speech recogniser of its own.

## Trying it on one PC

Two softphones, the second calling the first with video
([the softphone's testing switches](../../../src/Softphone/desktop/README.md)):

```
Softphone.exe --port 5080 --profile b --fake-media --plugins 3
AgentAvatar.exe --profile b
Softphone.exe --port 5070 --profile a --fake-media --video --dial sip:b@127.0.0.1:5080 --hangup-after 60
```

The second softphone's fake microphone only beeps. To give the avatar something to hear, point
Chromium's fake microphone at a WAV file of speech (16-bit PCM, with a few seconds of silence at
each end so the greeting and the replies have room) before starting that softphone. These are
the arguments the softphone gives WebView2 itself with `--fake-media`, and the file:

```
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--disable-features=WebRtcHideLocalIpsWithMdns --autoplay-policy=no-user-gesture-required --use-fake-device-for-media-stream=fps=30 --use-fake-ui-for-media-stream --use-file-for-fake-audio-capture=C:\path\to\caller.wav"
```

Windows' own speech makes one:

```
Add-Type -AssemblyName System.Speech
$speech = New-Object System.Speech.Synthesis.SpeechSynthesizer
$speech.SetOutputToWaveFile("C:\path\to\caller.wav", (New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, "Sixteen", "Mono")))
$prompt = New-Object System.Speech.Synthesis.PromptBuilder
$prompt.AppendBreak([TimeSpan]::FromSeconds(9))
$prompt.AppendText("Hi, this is Bob from Bob's Bikes. I'm calling about the repair on your bike. It's ready to pick up.")
$prompt.AppendBreak([TimeSpan]::FromSeconds(14))
$speech.Speak($prompt)
$speech.Dispose()
```
