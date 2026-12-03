# WebRTC Max Cartoon

A demo that streams a talking **Max Headroom** cartoon to a WebRTC browser, with its
speech and its replies in the cloud: **ElevenLabs** for the voice and the speech
recognition, and **OpenAI** (or any OpenAI-compatible endpoint) for the replies. You **talk
to** him with your microphone, and the Say box makes him say something verbatim. The
cartoon is drawn with SkiaSharp in process, so there are no models to download: set the API
keys and run. There are two cartoons to pick from on the page: the default one, and a boxy one.

For the photoreal **Wav2Lip** Max, with everything in process and offline, see
[WebRTCMaxWav2Lip](../WebRTCMaxWav2Lip).

It's built on the [SIPSorcery.RealtimeAgents](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents)
library: each call is an `AgentSession` on a `PeerConnectionMediaStream`, and the speech
engines come from its ElevenLabs package. The session does the listening, the replies,
barge-in (talk over him and he stops) and the playout; this app picks the engines, draws the
cartoon and serves the page.

```
 mic (browser) ─► WebRTC audio ─► PeerConnectionMediaStream ─► AgentSession
                                                                 │
      ElevenLabs speech recognition ─► OpenAI ─► ElevenLabs voice (sentence by sentence)
                                                                 │
               WebRTC audio ◄─ the voice, paced in real time  ◄──┤
                                                                 │
               WebRTC video ◄─ H264 ◄─ the cartoon ◄─ PushAudio ◄┘
```

## Pieces

| File | Role |
|------|------|
| `Program.cs` | ASP.NET host: `/offer` (send/recv WebRTC; `?avatar=cartoon` or `?avatar=boxy` picks the cartoon), `/say`, `/events`, `/diagnostics`. Sets up the engines, then gives each call an `AgentSession` with Max's instructions, greeting and cartoon. |
| `AppDiagnostics.cs` | The parts of `GET /diagnostics` any of the demos would report the same way: an engine that's loading or off, the call, and the runtime. `Program.Diagnostics` adds the engines. No keys, and no STUN or endpoint credentials, go in it. |
| `CartoonAvatarRenderer.cs` | The SkiaSharp cartoon, on the library's `AvatarRendererBase`. `PushAudio` maps each window's loudness onto one of the 0-21 viseme mouth shapes, as the voice plays. |
| `BoxyCartoonAvatarRenderer.cs` | The boxy cartoon, from the maxheadroom repository's Max demo, on `AvatarRendererBase` in the same way. Its mouth works as the other cartoon's does. |
| `EchoChatClient.cs` | The stand-in `IChatClient` when no LLM is configured: Max repeats what you say. |
| `wwwroot/index.html` | Browser client: connect (captures the mic), the cartoon picker, a mic mute toggle, the Say box, a notice above the video when the speech recognition, model or voice is missing (from `/diagnostics`), with the controls that need it turned off, a speech log fed by `/events`, and a **Diagnostics** panel fed by `/diagnostics`: the avatar, video encoder, speech recognition, model and voice in use, the call and the runtime. |

## Run

```powershell
$env:ELEVENLABS_API_KEY = "<your ElevenLabs key>"
$env:OPENAI_API_KEY     = "<your OpenAI key>"
dotnet run
```

Then browse to <https://localhost:5444> (accept the dev cert), pick a cartoon (**Avatar**,
used from the next Connect), click **Connect** and Max should appear and greet you. The
browser asks for **microphone** permission: grant it and **talk to him**. What you say is
recognised and answered, and both sides appear in the speech log. The **Say** box makes him say something verbatim, and **Mute mic** stops him
listening. Use a headset (or rely on the browser's echo cancellation) so he doesn't hear
himself.

Without `ELEVENLABS_API_KEY` the cartoon still shows, but can't speak or listen. Without a
model, Max repeats what you say. The page says so above the video, and turns off the Say box
and the mic when there's no voice or speech recognition.

Check each engine without a browser: `dotnet run -- --tts-test "hi"` (the ElevenLabs voice,
to `tts_test.wav`) and `-- --llm-test "hi"` (one reply in character). `-- --snapshot` draws
a few still frames of the cartoon to `maxheadroom_visemeN.png`, and `-- --snapshot boxy`
the boxy one's to `maxheadroom_visemeN_boxy.png`.

## ElevenLabs

[ElevenLabs](https://elevenlabs.io) is a paid cloud service. Its key switches on both the
voice (TTS) and the listening (STT, its "scribe" model):

```powershell
$env:ELEVENLABS_API_KEY   = "<your key>"
$env:ELEVENLABS_VOICE_ID  = "6WwXjDDEMyNmFG95zycZ"   # optional, TTS voice, default "Eldrin - Crisp British Baritone"
$env:ELEVENLABS_MODEL     = "eleven_turbo_v2_5"        # optional, TTS model, low-latency default
$env:ELEVENLABS_STT_MODEL = "scribe_v1"                # optional, STT model default
$env:ELEVENLABS_BASE_URL  = "https://api.elevenlabs.io" # optional, another API address (data residency, say)
```

**The voice has to be on the account.** Max's voice, Eldrin - Crisp British Baritone, is a Voice
Library voice, and the API only speaks with voices on the account: its own, the default
voices, and Library voices once they're added to it (**My Voices**). ElevenLabs says Library
voices aren't available through the API on the free plan. At startup the demo checks the voice
by saying "Hi." with it, a few characters of credit. If ElevenLabs won't speak with it, one of
the account's own voices that will stands in (a male one if there is), and the page and the
log say why. To fix it, add Eldrin to My Voices, or set `ELEVENLABS_VOICE_ID` to one of the
account's voices (`GET https://api.elevenlabs.io/v2/voices` lists them). If no voice on the
account will speak, or the key itself is refused, Max can't speak. Finding a stand-in needs
the key's `voices_read` permission.

The package requests raw `pcm_16000` audio, so there is no MP3 to decode: it feeds straight
into the playout and the lip sync.

**Low-latency streaming (`ELEVENLABS_STREAMING=true`).** Switches both directions to
ElevenLabs WebSockets:

- **TTS** opens `/stream-input`, is fed the LLM's reply as it's generated, and plays the
  audio as it arrives, so Max starts talking sooner.
- **STT** opens `/v1/speech-to-text/realtime` (Scribe v2) and streams the mic straight up,
  with **server-side VAD** rather than buffering until silence, so he hears you sooner.

```powershell
$env:ELEVENLABS_STREAMING = "true"
```

This is a prototype; the realtime STT commit strategy and message field names are best
confirmed against your account.

## OpenAI, or another OpenAI-compatible endpoint

`OPENAI_API_KEY` gets Max's replies from OpenAI, from `gpt-5-mini` unless `LLM_MODEL` names
another model.

Any server with an OpenAI-compatible chat endpoint works instead: a local
[Ollama](https://ollama.com) or LM Studio, or a hosted gateway. Set `LLM_ENDPOINT` to its chat
completions URL and `LLM_MODEL` to match, e.g. `http://localhost:11434/v1/chat/completions` and
`llama3.2` for Ollama, or OpenRouter with `LLM_API_KEY` sent as its bearer token.
`LLM_ENDPOINT` takes priority over `OPENAI_API_KEY`, and the OpenAI key is never sent to it.
The client is Microsoft.Extensions.AI's OpenAI adapter; any other `IChatClient` (Azure OpenAI,
say) drops in the same way.

## Notes

- The cartoon's lip sync maps the voice's loudness onto a handful of the 22 viseme ids
  (0-21), which is approximate next to phoneme-accurate visemes. `VISEME_LEAD_MS` leads the
  mouth ahead of the audio, to make up for the video path being slower than the audio's.
- The audio track is send/recv. The media stream offers Opus first, then G.711 and G.722, so
  the browser's microphone reaches the recogniser as wideband speech.
- Each call has its own session, listening to its own microphone; `/say` goes to the most
  recently connected one.
- `WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER` and `STUN_URL` (`url;username;password`) set the
  ICE options, as in WebRTCMaxWav2Lip.
