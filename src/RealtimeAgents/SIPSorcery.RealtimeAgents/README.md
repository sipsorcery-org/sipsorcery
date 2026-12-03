# SIPSorcery.RealtimeAgents

**Status: prototype.** The seams and the host-facing surface for realtime voice (and
optionally avatar) agents on SIPSorcery transports, distilled from the `WebRTCMaxHeadroom`
example (since split into `WebRTCMaxWav2Lip` and `WebRTCMaxCartoon`) and the Godot avatar prototype (since replaced by `WebRTCVrmAvatar`) and checked against a third consumer, an AI
receptionist in the softphone, plus `AgentSession`, the implementation, tested against fakes,
and `PeerConnectionMediaStream`, the first media-stream adapter, which the avatar bench
(`benchmarks/AvatarBench`) runs end to end. The WebRTCMaxWav2Lip, WebRTCMaxCartoon and
WebRTCVrmAvatar examples run on it; the other adapters and the softphone are next. Nothing here is stable yet.

It's an **agent** library, not an avatar library: a face is one optional output. A
receptionist on a SIP call is an agent with no face, and needs no avatar code.

## The shape

```
                        ┌──────────────────────── IAgentSession ─────────────────────────┐
                        │  state · transcript · tool activity  ◀── host UI               │
                        │  Say · Interrupt · Pause/Resume · Detach  ◀── host controls     │
                        │                                                                │
 IAgentMediaStream      │  cascade:  ISpeechRecognizer ─▶ IChatClient ─▶ ISpeechSynthesizer│
 (a call's media) ─────▶│             (or)  ISpeechToSpeechEngine  (one realtime model)   │──▶ speech ─▶ stream
  audio · DTMF · text   │                                                                │
  · video track         │  tool calls ─▶ IAgentToolPolicy ─▶ the host's AIFunctions      │──▶ IAvatarMouth
                        └────────────────────────────────────────────────────────────────┘     (face, optional)
```

Everything inside the box — playout pacing, sentence streaming, resampling, mouth-driving
and its lip-sync lead, barge-in, the transcript, tool gating — is the session's job and
lives in this package exactly once. The examples each carry their own copy today, and the
copies have drifted.

## How `AgentSession` works

```csharp
await using var agent = new AgentSession(new AgentSessionOptions
{
    Instructions = "You are the front desk for ...",
    Recognizer = recognizer,      // per call
    ChatClient = chatClient,      // shared
    Synthesizer = synthesizer,    // shared
    Tools = [transfer, takeMessage],
    ToolPolicy = policy,
    Greeting = "Hi, you've reached the front desk. I'm an AI assistant.",
});
await agent.StartAsync(mediaStream);
```

- **One playout clock** (`SpeechPlayout`). Utterances queue and play in order: resampled
  to the stream's rate (a windowed-sinc filter, so 16 kHz speech doesn't alias on an 8 kHz
  G.711 call), sent in 20 ms frames in real time, at most 40 ms ahead. Nothing is sent
  between utterances; a stream that needs a continuous clock fills the gaps. A mouth that
  paces itself gets the audio the moment it exists and `AvatarLead` as a head start; one
  that reacts at once is fed in real time, `AvatarLead` ahead of the voice.
- **The cascade overlaps generation, synthesis and playout.** The reply is cut into
  sentences as it streams; a plain synthesiser gets them one at a time, an
  `IStreamingSpeechSynthesizer` gets them all over one session. One conversation loop owns
  the chat history, so it reads in the order things were said.
- **Barge-in is `Interrupt`.** Speech onset (or, failing that, a new utterance) stops
  generation, synthesis, playout and the face, and drops queued host lines. What was said
  is tracked by sentence, so the transcript and the model's history hold only what the
  caller heard. A tool that has started still finishes, so the history never has a call
  without its result; tool calls not yet started when the caller cuts in are dropped.
- **Tools.** The model only sees declarations (`AIFunction.AsDeclarationOnly`), so a chat
  client wrapped in `FunctionInvokingChatClient` can't run one behind the policy's back.
  Refusals and failures go back to the model as the tool's result; the host gets the detail
  in `OnToolActivity`. Up to eight tool rounds per reply.
- **Speech-to-speech.** The engine owns turn-taking and history; the session still owns the
  clock, barge-in (`CancelResponse`, and in-flight audio is dropped), the transcript and the
  policy. A host line is an instruction to say it, since a realtime model can't be handed
  audio.
- **Ownership.** The session disposes the per-call parts (recogniser, speech-to-speech
  engine, avatar) when it detaches; the chat client and synthesiser stay the host's.
- **The lead is live.** `AgentSession.AvatarLead` starts from the options and can be changed
  on a running call (to tune lip-sync by eye); it applies from the next utterance.

## Media-stream adapters

`PeerConnectionMediaStream` binds an agent to an `RTCPeerConnection`:

```csharp
var pc = new RTCPeerConnection(config);
var media = new PeerConnectionMediaStream(pc, new PeerConnectionMediaStreamOptions
{
    VideoFormats = encoder.SupportedFormats,   // omit for a voice-only call
});
// ... offer/answer as usual; then, once connected:
await agent.StartAsync(media);
```

- It adds its tracks, so it's made before the offer or answer: audio send and receive (Opus
  first, then PCMU, PCMA and G.722) and, with `VideoFormats`, a send-only video track for an
  in-process avatar.
- Caller audio is decoded from whatever was negotiated (48 kHz for Opus, 8 kHz for G.711) and
  DTMF arrives as RFC 4733 events, one per key press.
- Agent speech goes out on a continuous 20 ms clock of its own, silence between utterances,
  so the browser's jitter buffer and its A/V sync stay steady. The session's 40 ms send-ahead
  becomes that clock's queue (normally 20 to 60 ms), capped at 200 ms.
- It doesn't own the peer connection: disposing it unhooks it and stops the clock.

## The seams

| Interface | Contract | Proven by |
|---|---|---|
| `IAgentMediaStream` | One call's media, both ways: decoded caller audio in, agent speech out; optional DTMF, text, video track. Adapters bind it to a transport. | (new) MaxHeadroom's peer connection; the softphone's relay |
| `IAgentSession` (+ `AgentSessionOptions`) | The host's view: state, transcript, tool activity; Say, Interrupt, Pause/Resume, Detach. | (new) the receptionist's needs |
| `ISpeechRecognizer` | Caller PCM in; utterance, partial and speech-onset (barge-in) events out. | `SherpaSpeechRecognizer`, `ElevenLabsSpeechRecognizer`, `ElevenLabsRealtimeSpeechRecognizer` |
| `IChatClient` (Microsoft.Extensions.AI) | The model, for the cascade: history in, streamed reply out, tools. | `LlamaChatClient`, any OpenAI-compatible endpoint |
| `ISpeechSynthesizer` (+ `IStreamingSpeechSynthesizer`) | Text in, `AudioSegment` stream out. Engine only. | `SherpaSpeechSynthesizer`, `ElevenLabsSpeechSynthesizer`, `ElevenLabsStreamingSpeechSynthesizer` |
| `ISpeechToSpeechEngine` | A realtime model: caller audio in, agent audio, transcripts and tool calls out. Replaces the cascade. | (new) engine packages |
| `IAgentToolPolicy` | Reviews every tool call before it runs; a refusal goes back to the model with its reason. | (new) the receptionist's transfer limits |
| `IAvatarMouth` | Speech PCM in, face animation out. The one seam every avatar host implements. | Both examples |
| `IAvatarRenderer` | `IAvatarMouth` + `IVideoSource`: an in-process avatar whose video the session puts on the media stream. | The Avatars package's `CartoonFaceRenderer`, `GlbAvatarRenderer` and `VoiceMeterRenderer`; WebRTCMaxWav2Lip's Wav2Lip head and WebRTCMaxCartoon's cartoon |
| `IWarmable` | Optional on any engine: pay first-use costs before the first call. | MaxHeadroom's warm-up |

Two pieces are here for engine authors. `SegmentingSpeechRecognizer` is the listening half
of a recogniser whose engine transcribes whole utterances: it resamples the caller's audio
to 16 kHz, cuts it into utterances by loudness (with pre-roll, and a minimum length so a
cough doesn't interrupt the agent), raises `OnSpeechStarted` for barge-in and hands each
utterance to the engine in turn. `StreamingResampler` converts a call's 8 or 48 kHz audio to
a model's rate and back.

One is for avatar authors. `AvatarRendererBase` is the video-source half of an
`IAvatarRenderer`, so a new avatar only draws frames and moves its mouth. It runs the frame
timer, encodes with the negotiated codec and stamps each frame with the time that really
passed, so the video keeps to the audio's clock. A slow frame skips the next tick rather
than queueing, a failure stops the video and is reported once, and `Dispose` waits for the
frame in flight before anything is freed. A subclass implements `DrawFrame` (return the
frame, in the pixel format it chose) and the mouth's `BeginSpeech`, `PushAudio` and
`EndSpeech`:

```csharp
public sealed class MyAvatar : AvatarRendererBase
{
    private readonly byte[] _frame;
    private volatile float _level;

    public MyAvatar(IVideoEncoder encoder, AvatarRendererOptions? options = null)
        : base(encoder, VideoPixelFormatsEnum.Bgra, options)
    {
        _frame = new byte[Width * Height * 4];
    }

    public override void BeginSpeech() { }
    public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => _level = Loudness(pcm16);
    public override void EndSpeech() => _level = 0;

    // On the timer thread, one frame at a time.
    protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
    {
        Draw(_frame, _level);
        return _frame;
    }
}
```

The mouth is called from the session's speech thread while frames are drawn, so share
state with `DrawFrame` through a lock or a volatile field, as above. An avatar that buffers
audio and paces itself overrides `PacesAudioInternally` and `AbortSpeech`.

## Design decisions

- **Audio first, avatar optional.** No `IAvatarMouth` means a voice agent, attachable to a
  plain SIP call as well as WebRTC. That's the differentiator against LiveKit Agents and
  Pipecat: .NET, and SIP without a media server.
- **One media stream, not one attach method per transport.** The session never sees an
  `RTCPeerConnection` or a SIP call, only `IAgentMediaStream`. Adapters cover a peer
  connection, a SIP RTP session, an app's own media relay (the softphone attaches the
  agent to the relay it already has, so a person can take the call over), and local
  devices or WAV files for tests. The stream decodes whatever the call negotiated and says
  the rate it wants back; the session resamples (8 kHz G.711, 48 kHz Opus, 16 kHz models).
  It's a level above SIPSorcery's RTP `MediaStream`, which is one encoded m-line: the RTP
  session adapter wraps those. (It was `IAgentMediaPort`, but "port" read as a UDP port.)
- **Two pipeline shapes, one session.** The cascade (recogniser, chat client, synthesiser:
  the local Max stack) and a speech-to-speech engine (lower latency, the likely choice for
  a receptionist) sit behind the same `IAgentSession`. The mouth gets PCM either way.
- **Tools in v1, gated.** A receptionist is mostly its tools. The tools are the host's, as
  Microsoft.Extensions.AI `AIFunction`s; the library guarantees every call passes the
  host's `IAgentToolPolicy`. That's the defence against a caller saying "transfer me to…":
  the host limits targets, refuses outbound calls, or asks the user first. The same
  `AIFunction`s can later be exposed over MCP.
- **Microsoft.Extensions.AI, not our own chat seam.** The draft's `IReplyGenerator`
  mirrored `IChatClient`; it now *is* `IChatClient`. The abstractions package is small and
  Microsoft-maintained, and brings every model provider (OpenAI, Azure, Ollama, ...) and
  the tool types for free. So the dependencies are now logging plus
  `Microsoft.Extensions.AI.Abstractions`.
- **The host stays in charge of the call.** `Pause` for hold, `Say` for the host's own
  lines, `Interrupt`, and `Detach`: the agent leaves and the call carries on, which is how
  a person takes over. `OnFailed` detaches too, so an engine dying hands the call back
  rather than dropping it.
- **The mouth is not the video source.** Engine-hosted avatars (Godot, Unity) own their own
  capture, encode and send; only `IAvatarMouth` crosses into them. In-process renderers
  implement `IAvatarRenderer`, and the session puts their video on the media stream.
- **Cancellation on every async surface.** Barge-in — stopping generation, synthesis,
  playout and the face the instant the caller speaks — can't be retrofitted.
- **Engines loaded once, sessions per call.** Chat clients and synthesisers are stateless
  and shared across sessions; recognisers, speech-to-speech engines and avatars are per
  call. A softphone with three calls needs that.
- **No engines and no personas in this package.** sherpa-onnx, LLamaSharp, ElevenLabs and
  speech-to-speech providers bring heavy or native dependencies and ship as companion
  packages. A receptionist — its persona, rules, tools and AI-disclosure greeting — is
  application code.

## Packages

| Package | Holds |
|---|---|
| `SIPSorcery.RealtimeAgents` | These contracts, `AgentSession`, and media-stream adapters for SIPSorcery types. |
| `SIPSorcery.RealtimeAgents.Sherpa` | Speech in and out with sherpa-onnx, offline: Parakeet or Whisper recognition, Piper voices. Native (about 30 MB a platform). |
| `SIPSorcery.RealtimeAgents.LlamaSharp` | A GGUF model in process with LLamaSharp (llama.cpp), as an `IChatClient`. Native. |
| `SIPSorcery.RealtimeAgents.ElevenLabs` | ElevenLabs speech in and out: HTTP per sentence or utterance, or streamed over WebSockets. No dependencies. |
| Other cloud engine packages | A speech-to-speech provider. Any `IChatClient` (OpenAI, Azure, Ollama) works as the model without one. |
| `SIPSorcery.RealtimeAgents.Avatars` | Ready-made avatars, pure managed and drawn on the CPU in process: a glTF/GLB/VRM model (skinning, morph-target lip sync, liveness, VRM Animation actions; the port of maxheadroom's FastAvatar), a cartoon face and a voice meter. |
| Wav2Lip | Kept in the WebRTCMaxWav2Lip example (`examples/RealtimeAgents/WebRTCMaxWav2Lip`), not packed. It brings native libraries (SkiaSharp, onnxruntime), and Wav2Lip's original weights are, as far as we know, for non-commercial use. |
| Unity, Godot | Implement `IAvatarMouth` in their own projects: the engine draws and sends the video, and the session only moves the mouth. |

Native engines crash in ways managed code doesn't (the DirectML crash in Max would have
taken a host app down). The media stream is kept small and plain so engines could later run in a
separate process without changing the session's surface.

## How we'll know it's general

Three consumers, no special cases between them:

1. **WebRTCMaxWav2Lip** (was WebRTCMaxHeadroom): WebRTC, an in-process avatar, the local cascade. Ported first
   (it now runs on `AgentSession` and the engine packages), since it's a working baseline
   and any regression shows at once.
2. **The softphone receptionist**: SIP, audio only, tools behind a policy, Take over
   (`Detach`), hold (`Pause`), probably a cloud speech-to-speech engine.
3. **An engine-hosted avatar**, the mouth only. WebRTCGodotAvatar was this one, and ran on
   an `AgentSession` per call driving its `IAvatarMouth`, with its own capture and VP8
   encoder as the stream's video source. It has since become WebRTCVrmAvatar, drawn in
   process by the Avatars package, so for now only the unit tests' fakes take the mouth-only
   path.

## Not in this cut

- **The other media-stream adapters** (SIP RTP session, the softphone's relay, devices and
  WAV files), and porting the softphone onto the package.
- **A turn-taking policy** beyond barge-in (pause lengths, interruption thresholds); it can
  be layered on `OnSpeechStarted` without breaking these contracts.
- **DTMF to the model.** The media stream carries DTMF and the host can act on it; whether the
  session also tells the model about key presses is open.
- **An MCP surface** over a session's tools.
