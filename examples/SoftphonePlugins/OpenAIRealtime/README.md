# OpenAI Realtime: a SIPSorcery Softphone plugin

A plugin for the [SIPSorcery Softphone](../../../src/Softphone/desktop/README.md): an OpenAI
Realtime voice agent answers the calls you don't. It greets the caller, talks with them, and
hangs up when the conversation is over. The softphone's call card shows what each side said, with
**Take over** to talk to the caller yourself.

How plugins work, and the pipe's messages: [PLUGINS.md](../../../src/Softphone/desktop/PLUGINS.md).
The smallest plugin, to start your own from, is the [answering machine](../AnsweringMachine).

## Running it

1. In the softphone's Settings, under **Plugins**, turn on **Let plugins answer calls for me**.
2. Run the plugin with your OpenAI API key:

   ```
   $env:OPENAI_API_KEY = "<your key>"
   dotnet run
   ```

3. Back in Settings, **Allow** *OpenAI Realtime*. Calls you don't answer in 20 s (you can
   change that there) now go to it, and so can a ringing call: **Send to OpenAI Realtime**.

Each call is a Realtime session of its own, billed by OpenAI by the minute of audio. A call is
cut off after 10 minutes unless you say otherwise.

| Option | |
|---|---|
| `--profile <name>` | The softphone profile to answer for (`default` unless the softphone was started with `--profile`). |
| `--instructions <text>`, `--instructions-file <path>` | Who the agent is and what it does on a call. By default it takes a message for you. The plugin adds the caller's name and number, that it's on the phone, and when to hang up. |
| `--model <name>` | The Realtime model (`gpt-realtime-2.1`). |
| `--voice <name>` | `marin` (the default), `cedar`, `alloy`, `ash`, `ballad`, `coral`, `echo`, `sage`, `shimmer` or `verse`. |
| `--transcription <model>` | The model that writes down the caller's side for the call card (`gpt-transcribe`), or `none`. |
| `--max-minutes <n>` | Hangs up a call after this long (10). |
| `--endpoint <url>` | A Realtime WebSocket endpoint other than `wss://api.openai.com/v1/realtime`, such as a local test server. |

For example:

```
dotnet run -- --voice cedar --instructions "You answer the phone for Bob's Bikes. We're open 9 to 5, Monday to Saturday. Take a name and number for repairs."
```

It reconnects by itself when the softphone restarts, and stops with Ctrl+C.

## How it works

The softphone gives a plugin the call's audio as 16-bit PCM at the call's rate (8 kHz for
G.711, 16 kHz for G.722, 48 kHz for Opus), and takes its audio back the same way. The plugin
talks to OpenAI over a [Realtime WebSocket](https://platform.openai.com/docs/guides/realtime-websocket),
whose audio is 24 kHz PCM, so it needs no codec and no WebRTC stack: just a resampler each way
([`Resampler.cs`](Resampler.cs)).

[`RealtimeCall.cs`](RealtimeCall.cs) is one call:

- **Up:** the caller's audio, resampled to 24 kHz, goes to `input_audio_buffer.append` 20 ms at a
  time. OpenAI's turn detection (`server_vad`) decides when they've finished and starts a reply.
- **Down:** the model's audio (`response.output_audio.delta`) arrives faster than real time, so
  it's queued and fed to the softphone 80 ms ahead of the clock.
- **Talking over the agent:** on `input_audio_buffer.speech_started`, OpenAI cancels the reply.
  Over a WebSocket the client cuts it short: the plugin drops the queued audio and sends
  `conversation.item.truncate` with how much the caller heard, so the model knows where it was
  cut off.
- **Hanging up:** the session has one tool, `end_call`. When the model calls it, the plugin lets
  the goodbye play, then hangs up.
- **The call card:** the status (*Talking*, *Listening*, *Saying goodbye*), both sides'
  transcripts, and a note for Recent (*talked with the agent for 1 min 12 s, the agent hung up*).

If OpenAI can't be reached, turns the key down, or closes the session, the plugin hangs up on
the caller and says why in the note.
