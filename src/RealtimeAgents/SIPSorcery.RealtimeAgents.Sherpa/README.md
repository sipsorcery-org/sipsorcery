# SIPSorcery.RealtimeAgents.Sherpa

**Status: prototype.** Speech in and out for a [SIPSorcery.RealtimeAgents](../SIPSorcery.RealtimeAgents)
agent, in process and offline, with [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx). No
service, account or Python: the NuGet package carries the native libraries for Windows,
Linux, macOS and Android, and a model is just a folder.

## What it does

- **`SherpaRecognizerModel` and `SherpaSpeechRecognizer`**: speech-to-text. Load the model
  once; give each call its own recogniser on it. The recogniser listens for utterances
  (`SegmentingSpeechRecognizer`), raises `OnSpeechStarted` when the caller starts talking so
  the agent stops, and decodes each utterance when it ends. Two model families are
  recognised from their files:
  - an encoder, decoder and joiner: a NeMo transducer, such as Parakeet TDT, the best open
    English model when this was written;
  - an encoder and decoder: a Whisper export.
- **`SherpaSpeechSynthesizer`**: text-to-speech with a Piper VITS voice. Load it once and
  share it across calls.

Both work on any call: the caller's audio is resampled from whatever was negotiated (8 kHz
G.711, 48 kHz Opus), and the session resamples the voice to the call.

## Use

```csharp
// Load once, at start-up.
var speechModel = SherpaRecognizerModel.Load(@"C:\models\sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
    new SherpaRecognizerModelOptions { LoggerFactory = loggerFactory });
var voice = SherpaSpeechSynthesizer.Load(@"C:\models\vits-piper-en_US-ryan-high",
    new SherpaSpeechSynthesizerOptions { LoggerFactory = loggerFactory });

// Per call. The session disposes the recogniser; the model and voice stay loaded.
var session = new AgentSession(new AgentSessionOptions
{
    Recognizer = new SherpaSpeechRecognizer(speechModel),
    Synthesizer = voice,
    ChatClient = chatClient,
    /* ... */
});
```

## Models

- **Speech-to-text**: any offline transducer or Whisper archive from
  [sherpa-onnx's ASR models](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models),
  extracted. The int8 files are used when they're there.
- **Voices**: any `vits-piper-*` archive from
  [sherpa-onnx's TTS models](https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models),
  extracted: the voice's .onnx, tokens.txt and espeak-ng-data.

## Performance

On an Intel i9-10900, CPU only:

- Parakeet TDT 0.6B (int8) loads in 2.5 s and decodes a 3 s sentence in about 350 ms;
  Whisper base.en loads in 1 s and takes about 400 ms. With the 600 ms of silence that ends
  an utterance, the caller is heard about a second after they stop. Both transcribed the
  test sentence exactly.
- The Ryan (high) Piper voice loads in 1.3 s and speaks a 3 s sentence in about 850 ms. A
  sentence is synthesised whole, so that's the wait before it starts; the agent session
  speaks a reply sentence by sentence, so only the first is waited for.

Decoding and synthesis are serialised on a loaded model, one utterance or sentence at a time.

## Notes

- sherpa-onnx brings its own onnxruntime.dll, from a newer onnxruntime than the last DirectML
  build. An app that also uses Microsoft.ML.OnnxRuntime has two packages claiming the same
  file; the WebRTCMaxHeadroom example (`examples/RealtimeAgents/WebRTCMaxHeadroom`) shows
  one way round it.
- Voice-activity detection is by loudness. Tune it with `SpeechSegmenterOptions` for a noisy
  line.
