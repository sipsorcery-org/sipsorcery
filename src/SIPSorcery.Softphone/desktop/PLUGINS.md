# Softphone v2 desktop – plugins (proposal)

**Status: agreed direction, nothing built yet.** How the desktop softphone takes plugins, and
the first one: an AI receptionist on `SIPSorcery.RealtimeAgents` that answers calls and acts on
them through tools that run in the softphone (answer, transfer, hold, take a message).

What it has to be:

- **Self-contained.** Someone who installs no plugin gets the softphone as it is: no AI
  packages, no speech or LLM engines, no new references in its build. The plugin host does
  nothing when there's no plugin.
- **General in shape, built for one.** A recorder, a transcriber or a CRM lookup could use the
  same seam, but only what the receptionist needs is built.

## Decisions

1. **A plugin is its own process**, not an assembly loaded into the app.
   - Agent engines bring native libraries that fight: Sherpa's onnxruntime and the DirectML
     build already clash in WebRTCMaxHeadroom, and an `AssemblyLoadContext` separates managed
     assemblies but not two native DLLs of the same name.
   - A native engine that crashes takes its process down (the RealtimeAgents README warns of
     it). Out of process, that's the plugin, not every call.
   - The plugin picks its own .NET version and dependencies, and updates on its own.
   - The cost is a local channel. Commands are rare, and the audio is about 50 packets a
     second, so it adds well under a millisecond against the recogniser, model and voice.
2. **The agent joins the call as a second local WebRTC leg on `MediaRelay`**, the way the page
   does, and the plugin answers it with `PeerConnectionMediaStream`. The softphone still
   decodes nothing, and RealtimeAgents needs no new adapter.
3. **The softphone owns routing; the plugin owns the conversation.** When a call goes to a
   plugin is a softphone setting. What the agent says and which tools it calls is the plugin's.
4. **Plugins describe UI, they don't script the page.** The page draws a fixed set of things
   (a strip on the call, a screening card, notes in Recent) from the plugin's messages.

## The shape

```
Softphone (as today, plus a plugin host)        Receptionist plugin (own exe, own dependencies)
 Phone ── MainForm ── page                        AgentSession + engines + tools
   │                                                 │
 PluginHost ◀── control: JSON over a named pipe ───▶ pipe client (message types)
   │
 MediaRelay ◀── media: a second local WebRTC leg ──▶ PeerConnectionMediaStream
```

## The control channel

A named pipe per plugin. The host starts the plugin with `--pipe <name> --token <token>
--profile <profile>`; the plugin connects and sends `hello` with the token, and the host
answers `welcome` with what the user granted it. Messages are JSON, camelCase, in the style of
MainForm's messages to the page, and every message about a call carries its `id`.

Host → plugin:

| Message | When |
|---|---|
| `welcome {granted, transferTargets}` | After `hello`: its permissions, and where it may transfer to. |
| `call-offered {id, from, to, account, reason}` | The routing rule gives it a call (`reason`: unanswered, declined, dnd, always). It answers `call-accept` or `call-pass`. |
| `media-offer {id, sdp}` | The relay's offer for the agent's leg, once the host has answered the call. |
| `call-state {id, state, reason?}` | Held, resumed, taken over, ended (and why). |
| `dtmf {id, tone}` | Each tone the caller presses, RFC 4733 or SIP INFO (`Phone` already sees both). |
| `transfer-progress {id, frag}` | The sipfrags of a transfer the plugin asked for. |
| `take-over {id}` | You pressed Take over: detach now. |
| `reply {replyTo, ok, error?}` | To each command below. |

Plugin → host:

| Message | What it does |
|---|---|
| `hello {token, name, version, protocol}` | Opens the channel. |
| `call-accept {id}` / `call-pass {id}` | Takes a call offered to it, or lets it carry on as if there were no plugin. |
| `media-answer {id, sdp}` | Its answer for the agent's leg. |
| `status {id, state}` | Listening, thinking, speaking, paused (`AgentState`), for the call's strip. |
| `transcript {id, speaker, text, interrupted}` | A line of the conversation, for the strip. |
| `hold {id, on}` | Holds the caller (re-INVITE, the page's music on hold), or takes them off. |
| `transfer {id, target, attended}` | Blind or attended transfer, to a granted target only. |
| `offer-to-user {id, summary}` | Screening: rings you with who it is and why (see below). |
| `hangup {id}` | Ends the call. |
| `call-notes {id, summary, message?, transcript}` | After the call: kept with its history entry. |
| `notify {text, id?}` | A notice in the page. |

A command the host refuses gets `reply {ok: false, error}`, and the plugin's tool returns that
error, so it reaches the model as the tool's result (which `AgentSession` already does with a
policy's refusals) and the agent can tell the caller.

## Media: a second local leg

Today each call has one `MediaRelay`: the SIP `RTPSession` on one side, the page's local
`RTCPeerConnection` on the other, offered exactly the codecs the SIP side negotiated, packets
passed through without decoding.

With a plugin on the call, the relay gets a second local peer connection, to the plugin,
offered the same way but over the pipe (`media-offer`, `media-answer`) instead of WebView2. The
plugin answers with a `PeerConnectionMediaStream` (audio only) and starts an `AgentSession` on
it.

- **The caller's audio goes to both legs**: the agent always hears it, and the page plays it
  only when you listen in.
- **One talker at a time.** The SIP side gets the agent's audio or the page's, never both. The
  relay already carries a new source on with its own sequence and timestamp offsets (for a
  transfer, or a call taken over in place), so switching talker reuses that.
- **Hold.** On hold the page is the talker, for its music on hold as today, and the agent is
  paused (`Pause`, then `Resume`).

## Routing: when a plugin gets a call

A setting beside Do not disturb, kept per profile: send calls to the receptionist **when I
don't answer** (after N seconds), **when I decline**, **when Do not disturb is on** (instead of
`486 Busy Here`), or **every call, first** (your phone rings only when the agent offers you the
call).

- If the plugin isn't running, passes, or doesn't answer `call-offered` within a couple of
  seconds, the call does what it would have done without it: rings on, is missed, or gets 486.
- The host answers the SIP call only after `call-accept`, so a call is never picked up by a
  plugin that can't take it.
- A call the agent holds is one of the 8 calls.

## Taking over and handing back

- **Take over** (on the call's strip): the host sends `take-over`, the plugin calls
  `Detach` (the agent leaves, the call carries on), and the host makes the page the talker. It's
  an ordinary call from then on.
- **Offer to the user** (screening): the agent keeps the caller company ("let me see if
  they're free") while the page rings with a card, *Alice Smith · about the invoice*: **Take
  it** is Take over; **Send back** tells the agent you can't, and it takes a message. No answer
  in 20 s is Send back.
- **Listen in**: the page plays the caller and the agent and sends nothing; Take over from
  there.
- **The plugin dies mid-call**: the pipe closes and the host treats the call as offered to you,
  with *The receptionist stopped* on the card. Not taken, it's ended and in Recent as missed,
  with the transcript so far.

## Tools and safety

The tools are the plugin's `AIFunction`s, and most send one of the commands above. Three
layers, hardest first:

1. **Grants, enforced by the host.** The permissions `plugin.json` asks for, approved by you
   when you enable it: answer calls, control the calls it holds, transfer (to you and to
   contacts you mark as transfer targets), read contacts. The host refuses anything outside
   them, and anything on a call the plugin doesn't hold. Placing calls isn't offered at all yet.
2. **The plugin's `IAgentToolPolicy`, per call**: for example, at most one transfer, and none
   after you've sent the call back.
3. **The instructions** (the prompt): the softest. A caller who talks the model into "transfer
   me to +44…" is still stopped by the first two.

The receptionist's first tools: `offer_to_user`, `take_message`, `transfer`, `end_call`. Its
greeting says it's an AI assistant.

## Discovery and lifecycle

- **Installed** in `%LOCALAPPDATA%\SIPSorcery\Softphonev2\plugins\<name>\`: `plugin.json` (name,
  executable, protocol version, the permissions it asks for) and the plugin's files. Shared by
  profiles; enabled, granted and routed per profile.
- **Started** by the host when enabled, at start-up, so engines warm up (`IWarmable`) before the
  first call. Stopped when the app closes; restarted after a crash, with a back-off. Settings
  shows whether it's running.
- **The plugin's own settings** (engines, keys, persona) are its own, in its folder, with
  secrets protected by DPAPI as the accounts are.

## What it costs the softphone

- `PluginHost.cs`: manifests, starting and restarting, the pipe, grants, routing messages to
  `Phone`. Inert without plugins.
- `MediaRelay`: a second local leg and the talker switch.
- `Phone`: the routing rule on incoming calls, and the commands mapped onto what it already does
  (`AnswerAsync`, hold, blind and attended transfer, hang up).
- The page: the call's strip (state, live transcript, Listen in, Take over, Hang up), the
  screening card, notes on the Recent entry, and the plugin's section in Settings. All hidden
  with no plugin enabled.
- No new package references.

## The receptionist plugin

- In `src/SIPSorcery.Softphone/plugins/Receptionist`, its own executable, referencing
  `SIPSorcery.RealtimeAgents` and the engine packages it uses.
- Per call: a `PeerConnectionMediaStream` and an `AgentSession` with a recogniser of its own;
  the chat client and synthesiser are loaded once and shared.
- Engines are its settings: the cascade, with ElevenLabs and an OpenAI-compatible model in the
  cloud, or Sherpa and LlamaSharp locally. There's no speech-to-speech engine package yet; one
  can come in behind `ISpeechToSpeechEngine` without touching the softphone.
- The pipe's message types and client: a small file or library the plugins share.

## Not in the first cut

- The web softphone: it has no host process.
- An always-on receptionist for when the app is closed: the same plugin with a SIP front end
  instead of the pipe.
- MCP on the plugin host, so other agents can drive the softphone.
- Placing calls (callbacks), a calendar tool, plugin-supplied pages.
- Video on the agent's leg (an avatar through `PeerConnectionMediaStream`'s video track).

## Open questions

- **Video calls**: what the caller sees while the agent has the call (the page's camera-off
  card, or nothing).
- **The plugin's settings UI**: a file and Open folder to start, or a page the plugin serves.
- **DTMF to the model**: the plugin gets the tones; whether the agent hears about them is open
  in RealtimeAgents too.
- **Notice to callers** that the call is transcribed, beyond the AI disclosure.
