# SIPSorcery.RealtimeAgents.ElevenLabs

**Status: prototype.** [ElevenLabs](https://elevenlabs.io) speech in and out for a
[SIPSorcery.RealtimeAgents](../SIPSorcery.RealtimeAgents) agent. It's a paid cloud service,
with the most natural voices of the engines here. No dependencies beyond the core package:
the APIs are called with .NET's own `HttpClient` and `ClientWebSocket`.

## What it does

| Engine | API | When |
|---|---|---|
| `ElevenLabsSpeechSynthesizer` | Text-to-speech over HTTP, a request per sentence | Simple, and fine for short replies. |
| `ElevenLabsStreamingSpeechSynthesizer` | Text-to-speech over a WebSocket: the reply's sentences go in as the model writes them, audio comes back meanwhile | The agent starts speaking sooner. |
| `ElevenLabsSpeechRecognizer` | Scribe over HTTP, an utterance at a time; the utterances are found locally | Heard a moment after the caller stops. |
| `ElevenLabsRealtimeSpeechRecognizer` | Realtime Scribe over a WebSocket; the service finds the utterances | Lower latency, and partial transcripts as the caller speaks. |

Both recognisers raise `OnSpeechStarted` when the caller starts talking, so the agent stops:
the HTTP one from local voice activity, the realtime one at the first partial transcript.

All audio is 16 kHz PCM both ways: nothing to decode, and the call's audio (8 kHz G.711,
48 kHz Opus) is resampled.

## Use

```csharp
var elevenLabs = new ElevenLabsOptions
{
    ApiKey = Environment.GetEnvironmentVariable("ELEVENLABS_API_KEY")!,
    VoiceId = "OZ0L6eISlOejga3XjDFt",   // The default: Talia - Warm Soft Guide.
    LoggerFactory = loggerFactory,
};

// Synthesisers are shared; recognisers are per call (the session disposes them).
var voice = new ElevenLabsStreamingSpeechSynthesizer(elevenLabs);

var session = new AgentSession(new AgentSessionOptions
{
    Recognizer = new ElevenLabsRealtimeSpeechRecognizer(elevenLabs),
    Synthesizer = voice,
    ChatClient = chatClient,
    /* ... */
});
```

`ElevenLabsOptions` also sets the models (`SpeechModel`, default `eleven_turbo_v2_5`;
`TranscriptionModel`, `scribe_v1`; `RealtimeTranscriptionModel`, `scribe_v2_realtime`), an
`HttpClient` to share, and `BaseUri`.

### Checking the voice

The API only speaks with a voice that's on the account: its own, the default voices, and Voice
Library voices once they're added to it (**My Voices**), and some Library voices only on a paid
plan. The default, Talia, is a Library voice. Any other voice fails on the call's first
sentence, so check it at startup instead:

```csharp
bool speaks = await ElevenLabsVoices.CanSpeakAsync(elevenLabs);       // Says "Hi." with it.
var voice = await ElevenLabsVoices.GetAsync(elevenLabs);              // Null: not on the account.
var theirs = await ElevenLabsVoices.ListAsync(elevenLabs, "male");     // The account's voices.
var standIn = await ElevenLabsVoices.FindSpeakingVoiceAsync(elevenLabs, "male");
```

`CanSpeakAsync` is the sure check, for a few characters of credit: a voice can be on the
account and still be refused. It's false when the voice is refused, and throws when the key,
the quota or the service is. `GetAsync` and `ListAsync` use no credits but need the key's
`voices_read` permission (a 401 without it). `FindSpeakingVoiceAsync` tries a few of the
account's voices, of the gender first and the default and its own before Library ones.
WebRTCMaxCartoon and WebRTCVrmAvatar use them to swap a voice the account won't speak with for
one it will.

## Notes

- A failed request throws (`HttpRequestException`, or `WebSocketException` for the
  WebSockets) with what the API said. The agent session then raises `OnFailed` and detaches,
  so the call carries on without the agent.
- The protocols are tested against a local stand-in for the API, not the live service. The
  HTTP calls are the ones the WebRTCMaxHeadroom example (now WebRTCMaxCartoon) made; the realtime recogniser's
  partial-transcript messages haven't been checked against a live account yet.
