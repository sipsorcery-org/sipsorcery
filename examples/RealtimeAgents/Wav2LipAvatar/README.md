# Wav2LipAvatar

A talking head from a single photo, as a class library that
[WebRTCMaxHeadroom](../WebRTCMaxHeadroom) and the [avatar bench](../../../benchmarks/AvatarBench)
share. `Wav2LipAvatarRenderer` runs the Wav2Lip model through onnxruntime (DirectML on Windows,
CPU elsewhere) to redraw the photo's mouth from the voice, and composites the frame with
SkiaSharp. It's built on the [SIPSorcery.RealtimeAgents](../../../src/RealtimeAgents/SIPSorcery.RealtimeAgents)
library's `AvatarRendererBase`, so an `AgentSession` can put it on a call. It buffers the voice
and paces the mouth itself.

It's an example, not a package: it brings native libraries (SkiaSharp, onnxruntime), and
Wav2Lip's original weights are, as far as we know, for non-commercial use.

## Use

```csharp
var options = new Wav2LipAvatarOptions
{
    ModelPath = @"C:\tools\wav2lip\wav2lip-onnx\checkpoints\wav2lip_gan.onnx",
    PersonaPath = "face.jpg",
    FaceBox = Wav2LipAvatarOptions.ParseFaceBox("120,380,200,440")!.Value,   // top,bottom,left,right
    Eyes = Wav2LipAvatarOptions.ParseEyes("250,190,50,30;340,190,50,30"),    // x,y,width,height
    LoggerFactory = loggerFactory,
};

// At start: loads the model and compiles it for DirectML, so the first call doesn't wait.
_ = Wav2LipAvatarRenderer.PreloadAsync(options.ModelPath);

// Per call. The renderer owns the encoder.
var avatar = new Wav2LipAvatarRenderer(new FFmpegVideoEncoder(), options);
```

- **The model** is the ONNX export of Wav2Lip, `wav2lip_gan.onnx` (or the plainer
  `wav2lip.onnx`); WebRTCMaxHeadroom's README says where to get it. It's loaded once per path
  and shared by every renderer.
- **The photo** should be front-facing, with the mouth closed and in view. It's stretched to
  the 640x480 frame, so a 4:3 photo keeps its shape. Use one you have the rights to; a
  generated face works.
- **The face box** is where the face is in that 640x480 frame, eyebrows to chin. Wav2Lip sees
  it as a 96x96 square and redraws its lower half, so a roughly square box, snug to the face,
  works best. The renderer doesn't find the face itself: measure the box once per photo.
- **The eyes**, optional, make it blink: the skin just above each is drawn down over it.
- **A matte**, optional, is a grayscale image of the figure (white) on its background (black).
  With one, a subclass can draw its own background behind the figure.

## A look of your own

By default the photo is drawn as it is. Subclass the renderer to change that; each hook runs
on the render thread, once a frame:

| Hook | What it does |
|---|---|
| `DrawBackground(canvas, frameIndex)` | Draws behind the figure, which shows where the matte lets it through. |
| `FigureTransform(frameIndex)` | Moves the figure: a zoom, a sway. |
| `ToBgr(bgra, bgr)` | Converts the finished frame to the BGR that's sent, and can grade its colours on the way. |

WebRTCMaxHeadroom's `MaxWav2LipAvatarRenderer` is one: an animated background, a zoom with
Max's head jerks, and a VHS grade.

## Two onnxruntimes

sherpa-onnx (the voice and speech recognition) bundles its own `onnxruntime.dll`, built
against a newer onnxruntime than the last DirectML build on NuGet, and both packages claim
the same file. So this project ships the DirectML build as `onnxruntime_directml.dll`, and
`Wav2LipAvatarRenderer` binds the onnxruntime managed API to it before its first call. The
file and the package's `ExcludeAssets="native"` both reach the projects that reference this
one, so an app gets sherpa's `onnxruntime.dll` and the DirectML one side by side with nothing
to add.
