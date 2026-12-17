# Softphone v2 desktop – plugins

**Status: version 1 built.** A plugin is a program on the same PC that answers calls for you:
an answering machine ([the sample](../../../examples/SoftphonePlugins/AnsweringMachine)), an
OpenAI Realtime voice agent ([the sample](../../../examples/SoftphonePlugins/OpenAIRealtime)), and
an AI receptionist on `SIPSorcery.RealtimeAgents` next. Version 1 gives a plugin the calls you
don't answer and their audio; the commands a receptionist needs (hold, transfer, ring you with
who's calling) come with it.

What it has to be:

- **Self-contained.** Someone who runs no plugin gets the softphone as it is: no AI packages, no
  speech or LLM engines in its build. With plugins off (the default) nothing listens.
- **Works with the Store build.** The softphone is going to the Microsoft Store as an MSIX
  package. Users install it from there, then run their own plugins next to it.

## Decisions

1. **A plugin is its own process**, not an assembly loaded into the app.
   - Agent engines bring native libraries that fight: Sherpa's onnxruntime and the DirectML
     build already clash in WebRTCMaxHeadroom, and an `AssemblyLoadContext` separates managed
     assemblies but not two native DLLs of the same name.
   - A native engine that crashes takes its process down (the RealtimeAgents README warns of
     it). Out of process, that's the plugin, not every call.
   - The plugin picks its own .NET version and dependencies, and updates on its own.
2. **The plugin connects to the softphone; the softphone doesn't start it.** (The proposal had
   the softphone start plugins installed in a folder of its own. The Store build changed that.)
   - A Store app shouldn't run programs it didn't ship, and a packaged app's writes under
     `%LOCALAPPDATA%` are virtualised, so a plugins folder the user drops files into isn't one
     the app would see.
   - Someone writing a plugin runs it from their IDE or a terminal, under a debugger, and
     restarts it at will. Nothing to install.
   - The plugin's lifetime is its own: it reconnects when the softphone restarts.
3. **The call's audio goes over the pipe as PCM**, and the softphone decodes and encodes it.
   (The proposal had a second local WebRTC leg on `MediaRelay`, answered by the plugin's
   `PeerConnectionMediaStream`. Changed because:)
   - SIPSorcery's own codecs do it in managed code (`AudioEncoder`: Opus, G.722, G.711), so it
     costs the softphone no new dependency, and a call's audio is about 50 frames a second.
   - A plugin needs nothing but the pipe: any language that can open a named pipe and read
     16-bit samples can be one. No WebRTC stack, no ICE or DTLS on loopback.
   - There's one media path to test, not a relay with two legs and a talker switch.
   - A RealtimeAgents plugin adapts PCM in a few lines (an `IAgentMediaStream` over the pipe).
4. **The softphone owns routing; the plugin owns the conversation.** When a call goes to a
   plugin is a softphone setting. What happens on the call is the plugin's.
5. **Plugins describe, they don't script the page.** The page draws a fixed set of things from
   the plugin's messages: its status, the conversation's last lines, a note in Recent.

## The shape

```
Softphone (Store app, plus a plugin host)                 A plugin (own exe, own dependencies)
 Phone ── PageHost ── page                                 its conversation
   │                                                         │
 PluginHost ◀── named pipe: JSON messages + PCM audio ──▶ SoftphonePluginClient (or any client)
   │
 PluginMedia: the call's SIP audio ⇄ PCM
```

| Where | What |
|---|---|
| `plugins/SIPSorcery.Softphone.Plugins` | The pipe's frames and messages (`PluginProtocol.cs`, the reference for other languages), and the client a .NET plugin uses (`SoftphonePluginClient`, `PluginCall`). No dependencies. |
| `shared/PluginHost.cs` | The pipe server, the user's answers about plugins, the rules for which calls go to one, and offering calls. |
| `shared/PluginMedia.cs` | A plugin's call: its SIP audio decoded for the plugin, the plugin's audio encoded and sent on a 20 ms clock. |
| `shared/Phone.cs` | Answering a call for a plugin, taking it over, and ending it. |
| `examples/SoftphonePlugins/AnsweringMachine` | The sample: a spoken greeting, a beep, and a message saved as a WAV file. |
| `examples/SoftphonePlugins/OpenAIRealtime` | An OpenAI Realtime voice agent answers: the call's PCM to and from a Realtime WebSocket session at 24 kHz. |

## The pipe

`\\.\pipe\SIPSorcery.Softphonev2.<session>.<profile>.plugins`: one per profile, open while
plugins are on in Settings, for the same Windows user only (`PipeOptions.CurrentUserOnly`, both
ends). `<session>` is the Windows session, as for the app's single-instance pipe.

Frames are a 4-byte little-endian length, a kind byte, and the body: kind 1 is a UTF-8 JSON
object with a `type`; kind 2 is audio, a 4-byte call id, a 4-byte sample rate, then 16-bit mono
PCM, all little-endian.

| Plugin → softphone | |
|---|---|
| `hello {protocol, name, description}` | First. The name is what you see, and allow, in Settings. |
| `call-accept {id}` / `call-pass {id}` | Takes a call offered, or lets it carry on as if there were no plugin. Within 3 s. |
| `call-status {id, text}` | What's happening, in a few words, for the call's card ("Recording a message"). |
| `call-transcript {id, speaker, text}` | A line said (`caller` or `agent`), for the card. |
| `call-notes {id, text}` | What the call came to, for its Recent entry ("left a 12 s message"). Counts for a few seconds after the call ends. |
| `call-hangup {id}` | Hangs up on the caller. |
| `log {text}` | A line in the softphone's log. |

| Softphone → plugin | |
|---|---|
| `welcome {protocol, profile, approved}` | The answer to hello. Not approved: you haven't decided yet. |
| `approved {}` / `denied {reason}` | Your answer in Settings. Denied, the pipe closes. |
| `call-offer {id, from, name, to, account, reason}` | A ringing call for it. `reason`: `unanswered`, `busy` (Do not disturb), `sent` (you sent it). |
| `call-start {id, sampleRate, codec}` | Answered: audio flows both ways at the call's codec's rate (8, 16 or 48 kHz). |
| `call-dtmf {id, digit}` | A key the caller pressed (RFC 4733 or SIP INFO). |
| `call-end {id, reason}` | Over for the plugin: `hung-up` (the caller), `taken-over` (you), `ended`. |

The softphone sends the caller's audio 20 ms at a time. The plugin sends its audio in real time
(a little ahead is fine): the softphone keeps at most 200 ms, plays silence when there's none,
and drops audio for a plugin that stops reading rather than let it hold up the call.

## Asking you

- Plugins are off until you turn them on (Settings, Plugins).
- The first time a plugin of a name connects, it waits, and Settings asks: *Answering machine
  wants to answer your calls*, with what it says it does, **Allow** and **Don't allow**. The
  gear is ringed meanwhile. The answer is kept per profile (`plugins-<profile>.json`, with the
  rules), and Remove in the list forgets it.
- The name is a label for asking you, not proof of who's connecting: anything running as you can
  claim it. That's no weaker than the rest of the app, whose files anything running as you can
  read. The pipe keeps out other Windows users.

## Routing: when a plugin gets a call

Kept per profile, in Settings:

- **Calls I don't answer**, after 10 to 60 s (20 by default), or never.
- **Calls while Do not disturb is on**: they go to the plugin without ringing here, instead of
  getting `486 Busy Here`.
- **Send to *plugin*** on any call ringing in, for this one.

The call goes to the plugins allowed and running, the longest connected first, each with 3 s
to take it. If none does, it does what it would have done without them: rings on, or gets
486. The softphone answers the SIP call only once a plugin has taken it, audio only. A plugin's
call is one of the 8 calls.

## On the call, and taking over

- The page shows the call as the plugin's (phase `agent`): the caller, the plugin's status,
  the last few lines said, **End** and **Take over**. It doesn't ring, and none of your devices
  are on it.
- **Take over**: the plugin is told (`call-end`, `taken-over`) and its audio stops; the call
  you're on goes on hold, your microphone opens, and the call is relayed to the page as any
  other. The relay carries on the plugin's sequence numbers and timestamps, so the far end hears
  no break in the stream.
- **The plugin stops mid-call** (it crashed, you closed it, or plugins were turned off): the call
  ends, *Answering machine stopped*. Ringing you instead would put a caller you didn't pick on
  your microphone.
- Recent notes the call *Answered by Answering machine*, with the plugin's notes if it sent
  some, or *then you took it*.

## Testing

`Softphone.exe --profile b --plugins 3` turns plugins on for the run (nothing saved), allows any
plugin without asking, and gives calls unanswered for 3 s to one. With the switches in the
[README](README.md#two-softphones-calling-each-other):

```
Softphone.exe --port 5080 --profile b --fake-media --plugins 3
AnsweringMachine.exe --profile b
Softphone.exe --port 5070 --profile a --fake-media --dial sip:b@127.0.0.1:5080 --hangup-after 20
```

## Next

- **The receptionist** (`examples/SoftphonePlugins/Receptionist`): an `AgentSession` per call on
  an `IAgentMediaStream` over the pipe, with the cascade's engines (ElevenLabs and an
  OpenAI-compatible model in the cloud, or Sherpa and LlamaSharp locally).
- **Commands for it**, each a message refused unless you've allowed it, so a tool the model calls
  gets the refusal as its result: `hold`, `transfer` (to contacts you mark), and
  **offer-to-user**: the agent keeps the caller company while the page rings with *Alice Smith ·
  about the invoice*; Take it is Take over, Send back has the agent take a message.
- **Listen in**: the page plays the caller and the agent, and sends nothing.
- **Every call, first**: a routing rule for the receptionist to answer before you're rung.

## Not in the first cut

- The web softphone: it has no host process.
- Video: a plugin's calls are audio only.
- Several plugins on one call, or a plugin placing calls.
- A plugin's own settings page in the softphone: a plugin has its own UI, if any.
