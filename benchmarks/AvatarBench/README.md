# Avatar bench

Plays the same canned lines through a real `AgentSession` call to the browser, so avatars,
video encoders and the lip-sync lead can be compared by eye, and by numbers, with no model,
microphone or live speech engine in the loop.

```
dotnet run
```

Open http://localhost:8090, pick an avatar and an encoder, and connect. Then:

- **Play** a line, or **Play all**. **Sync taps** ("Pa. Ba. Ma.") is the one to watch: the
  lips should close on each P, B and M as you hear it.
- Move the **lip-sync lead** while a line repeats. It's `AgentSession.AvatarLead`, changed on
  the live call, and applies from the next line.
- **Cut-off test** (or **Cut at ½**) interrupts a line part way, as a caller barging in would:
  the face should close its mouth at once, not finish the line.
- Type a line to hear it in the local voice (or as babble without one).
- **Record** what the browser plays, then step through the WebM frame by frame to measure
  the offset between a lip closure and its sound.

## What's measured

| Server | |
|---|---|
| Frames sent, frame gap | The renderer's real frame rate. A renderer skips a tick when the last frame is still encoding, so a slow encoder shows as a low rate, not as the video falling behind. |
| Encode avg / p95 / max | Per frame, with the bitrate and frame sizes. |
| To voice | From asking for a line to its first audio leaving the server. A face that paces itself (Wav2Lip) adds the lead here: the voice waits for it. |
| Audio clock queue | Speech waiting on the stream's 20 ms clock; normally 20 to 60 ms. |

| Browser (`getStats`) | |
|---|---|
| Frames shown, decoded / dropped, freezes, decode time | What the browser made of the video. |
| Video and audio jitter buffers | How long each is held before it's played; "video held vs audio" is the difference. |
| Audio concealed | Audio the browser had to make up. Anything above zero means the audio clock stalled. |

The numbers are only fair in a Release build (`dotnet run -c Release`): the managed encoders
are several times slower in Debug.

## The pieces

- **Avatars**: from the `SIPSorcery.RealtimeAgents.Avatars` package, all drawn on the CPU in
  process and reacting to the voice as it plays:
  - the **cartoon face** (`CartoonFaceRenderer`), a flat face that blinks, with a mouth
    shaped by the voice's loudness and brightness;
  - a **glTF** avatar (`GlbAvatarRenderer`): maxheadroom's Seed-san by default,
    `--vrm <file>` or `AVATAR_GLB_PATH` for another, with its `.vrma` actions from
    `--vrma <dir>`, `AVATAR_VRMA_DIR` or a `vrma` folder near the model. It's the one the
    WebRTCVrmAvatar example puts on a call;
  - the **voice meter** (`VoiceMeterRenderer`), the baseline: a bar that opens with the
    voice's level, as a mouth would, over a strip of the last 3 s of levels. It's drawn
    straight into I420 at next to no cost, so its frames are never late: any offset it shows
    between the bar and the sound is the video path's own.

  And the **Wav2Lip** head, from the [Wav2LipAvatar](../../examples/RealtimeAgents/Wav2LipAvatar)
  example library: a photo whose mouth the Wav2Lip model redraws, buffering the audio and
  pacing itself. It needs the model (`wav2lip_gan.onnx` or `wav2lip.onnx` in
  `C:\tools\wav2lip\wav2lip-onnx\checkpoints`, or `--wav2lip-model`) and a photo of your own,
  with the face's box in it; see [Wav2Lip](#wav2lip) below. Until then the page shows it as
  unavailable.
- **Video**: VP9 from vp9.net, and H264 or VP9 (libvpx) from FFmpeg when its shared
  libraries are installed.
- **Lines**: `lines.txt` holds the script, one `label: text` per line. On first run the bench
  speaks it with a local sherpa-onnx VITS voice into `lines/` (the default voice is
  `C:\tools\sherpa-tts\vits-piper-en_US-ryan-high`; `--voice <dir>` or `SHERPA_MODEL_DIR`
  picks another). `--make-lines` speaks them again. Without a voice, the lines play as
  speech-shaped babble, enough to move a mouth. Recordings of your own (an ElevenLabs voice,
  say) go in `lines/` as a 16-bit `.wav` with a `.txt` of the same name holding the words.
- **The call**: `PeerConnectionMediaStream` and `AgentSession` from
  `SIPSorcery.RealtimeAgents`, as an application would use them. The session's synthesiser
  plays the canned lines; its chat client is a stub that's never called, since the bench has
  no recogniser and only uses `Say`.

## Options

```
--urls <url>        Where the web server listens. The default is http://localhost:8090.
--lines <dir>       Where the lines' WAVs are. The default is lines/ beside lines.txt.
--make-lines        Speak every line in lines.txt again with the local voice.
--voice <dir>       A sherpa-onnx VITS voice for the lines and typed text.
--lead <ms>         The face's lead over the voice a call starts with. The default is 0.
--stun <url>        A STUN server for the ICE candidates.
--bind-port <port>  The UDP port for the media.
--ffmpeg-path <dir> Where the FFmpeg shared libraries are, if they aren't found on their own.
--vrm <file>        The glTF avatar's model, a .vrm, .glb or .gltf (AVATAR_GLB_PATH).
--vrma <dir>        Its VRM Animation actions (AVATAR_VRMA_DIR).
--wav2lip-model <file>
                    The Wav2Lip model (WAV2LIP_ONNX).
--persona <file>    The photo Wav2Lip animates (WAV2LIP_PERSONA).
--face-box <box>    Where the face is in it, top,bottom,left,right (WAV2LIP_FACE_BOX).
--eyes <boxes>      Its eyes, to blink, x,y,width,height;... (WAV2LIP_EYES).
```

## Wav2Lip

The Wav2Lip head animates a photo you supply; the bench has none of its own. Use one you have
the rights to (a generated face works), front-facing with the mouth closed. It's stretched to
640x480, so a 4:3 photo keeps its shape. Then tell the bench where the face is in that
640x480 frame, from the eyebrows to the chin, as `top,bottom,left,right`; a roughly square box,
snug to the face, works best. The eyes are optional and make it blink.

```
dotnet run -c Release -- --persona face.jpg --face-box 120,380,200,440 --eyes "250,190,50,30;340,190,50,30"
```

A box outside the frame, or one that won't parse, shows on the page as the reason Wav2Lip is
unavailable.
