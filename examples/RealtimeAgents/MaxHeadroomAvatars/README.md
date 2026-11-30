# MaxHeadroomAvatars

The two avatars from [WebRTCMaxHeadroom](../../WebRTCExamples/WebRTCMaxHeadroom), as a class library that the
example and the [avatar bench](../../../benchmarks/AvatarBench) share. Both are built on the
[SIPSorcery.RealtimeAgents](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents) library's
`AvatarRendererBase`, which runs the frame timer and the encoding, so an `AgentSession` can
put either on a call.

| Avatar | What it is |
|---|---|
| `Wav2LipAvatarRenderer` | A photoreal head from a single photo: Wav2Lip via onnxruntime (DirectML on Windows, CPU elsewhere) redraws the mouth from the voice, composited with SkiaSharp. It buffers the voice and paces the mouth itself, and needs its model and persona on disk; see WebRTCMaxHeadroom's README. |
| `CartoonAvatarRenderer` | A SkiaSharp cartoon whose mouth shape is picked from the voice's loudness as it plays. Needs no model files. |

It's an example, not a package: it brings native libraries (SkiaSharp, onnxruntime), and
Wav2Lip's original weights are, as far as we know, for non-commercial use.

## Two onnxruntimes

sherpa-onnx (the voice and speech recognition) bundles its own `onnxruntime.dll`, built
against a newer onnxruntime than the last DirectML build on NuGet, and both packages claim
the same file. So this project ships the DirectML build as `onnxruntime_directml.dll`, and
`Wav2LipAvatarRenderer` binds the onnxruntime managed API to it before its first call. The
file and the package's `ExcludeAssets="native"` both reach the projects that reference this
one, so an app gets sherpa's `onnxruntime.dll` and the DirectML one side by side with nothing
to add.
