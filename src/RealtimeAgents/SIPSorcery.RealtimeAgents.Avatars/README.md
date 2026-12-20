# SIPSorcery.RealtimeAgents.Avatars

**Status: prototype.** Ready-made faces for a [SIPSorcery.RealtimeAgents](../SIPSorcery.RealtimeAgents)
agent, drawn on the CPU, in process. They need no GPU, game engine, external process or
native library, so they run wherever .NET does.

| Avatar | What it is |
|---|---|
| `GlbAvatarRenderer` | A glTF, GLB or VRM model: skinning, lip sync from the voice, blinking and breathing, and VRM Animation actions. The port of maxheadroom's FastAvatar, a minimal take on what the Godot avatar did. |
| `CartoonFaceRenderer` | A flat cartoon face with the glTF avatar's lip sync: its mouth takes the vowel shapes from the voice, and it blinks, looks about and lifts its eyebrows as it speaks. Cheap at any size. |
| `VoiceMeterRenderer` | The voice's level as a bar that opens like a mouth, over a strip of the last few seconds. It costs next to nothing to draw, so it's a baseline for judging another avatar's sync, or a face for an agent that hasn't got one. |

All three are built on the core package's `AvatarRendererBase`, which is also the place to start
for an avatar of your own: it runs the frame timer, encoding and shutdown, and a subclass
draws frames and moves its mouth. See the core package's README. An avatar that needs a
native library (a graphics or ML runtime) belongs in a package of its own, so this one stays
pure managed.

## The glTF avatar

- **Draws the model**: skinning, morph targets and textures, with the rasterizer split across
  the cores. The model stays loaded and each frame only re-poses and redraws it.
- **Lip sync from the voice**: each window of speech audio sets the mouth straight away. Its
  loudness opens the mouth and its brightness picks between an open "aa" and a spread "ee".
  It needs no phoneme timings, so it works with any voice. The mouth eases open and shut
  rather than snapping.
- **Liveness**: blinking, and a gentle breathing sway of the hips, spine, neck and head.
- **Actions**: `TriggerAction("jump")` plays a VRM Animation (`.vrma`) clip. The camera
  pulls back from the face to the whole body, the clip plays once, and the camera comes back
  in.
- **Switching**: `SwitchModel(model)` draws another model from the next frame on, mid-call
  included, without stopping the video. The WebRTCVrmAvatar example uses it to change the
  avatar from its web page.

```csharp
// Load once and share: renderers only read the model.
var model = GlbAvatarModel.Load("Seed-san.vrm", actionsDirectory: "vrma", loggerFactory: loggerFactory);

// One renderer per call. It owns the encoder; frames are BGRA, which every SIPSorcery video
// encoder takes.
var avatar = new GlbAvatarRenderer(model, new VP9Codec(), new AvatarRendererOptions
{
    Width = 640,
    Height = 480,
    FrameRate = 25,
    LoggerFactory = loggerFactory,
});

// The session drives the mouth and puts the video on the call.
var session = new AgentSession(new AgentSessionOptions { Avatar = avatar, /* ... */ });
await session.StartAsync(mediaStream);

avatar.TriggerAction("clap");   // Plays "Clapping": an exact name, or the first that starts with it.
```

The encoder can be null for raw frames only (`OnVideoSourceRawSample`), to draw the avatar
somewhere other than a call.

### Models

- **glTF 2.0** (`.gltf`, `.glb`) and **VRM** 0.x and 1.0 (`.vrm`). VRM 0.x models face away
  from the camera and are turned round automatically; `faceAway` overrides that.
- **The mouth** moves through a VRM's `aa`, `ih`, `ou`, `ee` and `oh` expressions (VRM 0.x's
  `a`, `i`, `u`, `e` and `o` blend shape groups), which say which morph targets make each
  vowel. A model without them is matched by morph-target name: those five, and the common
  VRoid (`Fcl_MTH_A`), VRChat (`vrc.v_aa`) and other names for them.
  `GlbAvatarModel.LipSyncMorphs` lists what was found. A model with none still renders, with
  a still mouth.
- **The eyes** blink through a VRM's `blink` expression (or `blinkLeft` and `blinkRight`),
  else the morphs with "blink" in their name, or else an eye-close one, if there are any.
- **The face shot** is framed on what the mouth and the blink move, so a model whose whole
  body is one mesh, as an FBX export often is, still shows its head.
- **Textures** are PNG or baseline JPEG. A progressive JPEG, WebP or KTX2 texture is skipped
  with a warning and its material drawn in its base colour. Both decoders are this package's
  own, so there's no image library to license.
- **Node matrices**, which FBX exports write, are read as translation, rotation and scale.
- **Transparency**: alpha-masked cutouts are cut out, and blended materials are drawn over
  what's behind them, after everything opaque, farthest triangle first. That suits eyelashes,
  eye shadow and glasses; where two see-through surfaces cross, the wrong one can show in front.
- **Actions** need a VRM model: clips are retargeted onto its humanoid bone map. A plain
  glTF loads with no actions.
- **Not drawn**: MToon and other VRM shading (it's plain lit shading with nearest-neighbour
  texturing), spring bones (hair and clothes don't swing), and expressions' material binds
  (expressions move morph targets only).

### Performance

Every frame is drawn and encoded on the timer's thread. A frame that takes longer than the
frame interval skips the next tick rather than queueing it. Drawing scales with the pixel
count, so a smaller frame is the first thing to try on a slow host.

Measured with the avatar bench (`benchmarks/AvatarBench`), Release build, on an Intel
i9-10900 (10 cores). The model was Seed-san, a 45,000-triangle VRM 1.0, at 640x480:

| Encoder | Frame rate | Draw | Encode |
|---|---|---|---|
| VP9, vp9.net | 25 fps | 4.0 ms | 4.4 ms |
| H264, FFmpeg | 25 fps | 4.0 ms | 1.6 ms |
| VP9, FFmpeg | 25 fps | 4.1 ms | 2.4 ms |

Loading Seed-san, with its 15 textures and 18 actions, takes under a second. Set the log
level to Debug for the renderer's own frame rate and timings every 10 s.

## The cartoon face

```csharp
var avatar = new CartoonFaceRenderer(new VP9Codec(), new AvatarRendererOptions { LoggerFactory = loggerFactory });
```

A round yellow face on a dark background, drawn anti-aliased straight into BGRA. Its mouth
has the glTF avatar's lip sync: each window of speech sets it straight away, the voice's
loudness opening it and its brightness choosing between an open "aa" and a spread "ee",
eased so it doesn't snap. Open, it shows teeth and a tongue; shut, it smiles. It blinks every
few seconds, its eyes wander a little, and its eyebrows lift while it speaks.

The face is drawn once and each frame redraws only the eyes, eyebrows and mouth over a copy
of it: about 0.7 ms a frame at 640x480 and 1.4 ms at 1280x720 on the i9-10900, before
encoding. It fills most of the frame's shorter side, at any size. It's also a short example
of drawing an avatar of your own on `AvatarRendererBase` with no graphics library.

## The voice meter

```csharp
var avatar = new VoiceMeterRenderer(new VP9Codec(), new AvatarRendererOptions { LoggerFactory = loggerFactory });
```

The bar shows the RMS of the audio pushed since the last frame, from -50 dBFS (shut) to
0 dBFS (fully open), and the strip below it the last 80 frames' levels (3.2 s at 25 fps).
It reacts to the audio at once, as the glTF avatar does, and is drawn straight into I420 at
next to no cost, so its frames are never late: any offset it shows between the bar and
the sound belongs to the video path (the encoder, the network, the viewer's jitter buffer),
not to the avatar. The layout scales with the frame size.
