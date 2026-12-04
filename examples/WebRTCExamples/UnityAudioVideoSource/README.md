# Unity Audio/Video Source

Streams a Unity game's camera view and audio to a browser over WebRTC using SIPSorcery.
The game is the robot from Unity's **Get Started With Unity** template. Video is
VP9-encoded with `SIPSorcery.VP9`, a pure C# port of libvpx. Audio is Opus-encoded with
SIPSorcery's managed `AudioEncoder` (Concentus). Everything is managed code, so there is
nothing native to install.

This folder is an **overlay**, not a whole Unity project. The template's models,
textures and tutorial videos come to about 250 MB, so they stay out of the repo. You
create a project from the template in Unity Hub, and `setup.ps1` adds this example to it.

Tested with Unity **6000.6.12f1** and template `com.unity.template.get-started` 2.1.1.

## Prerequisites

- Unity 6 and Unity Hub.
- The .NET SDK, to build the SIPSorcery libraries.

## Run

1. In Unity Hub, create a new project from the **Get Started With Unity** template.
   Close the editor once the project has opened.
2. Add this example to it:

   ```powershell
   ./setup.ps1 -ProjectPath "C:\Users\me\My project"
   ```

   This builds SIPSorcery and SIPSorcery.VP9 for netstandard2.1 into
   `Assets/Plugins/SIPSorcery` and copies this folder's `Assets` into the project.
   Run it again after changing the library source. It also removes plugins earlier
   copies of this example used: the FFmpeg ones, and DLLs kept directly in
   `Assets/Plugins`, which Unity would refuse as duplicate assemblies.
3. Open the project. The first time, `SIPSorcerySceneSetup` places the PlayerRobot and
   the background music in `GetStarted_Scene` and saves the scene. The template ships
   that scene without the robot, and the robot carries the camera and the
   AudioListener. Run it again from the menu **SIPSorcery > Add Robot And Music To
   Scene**.
4. Open `GetStarted_Scene` and press Play.
5. Browse to <http://localhost:8081> and click **Connect**. The game view and audio play
   in the page. The line beside the button shows the received video frames and audio
   level.

## How it works

The code is in [WebRTCVideoSource.cs](Assets/Scripts/WebRTCVideoSource.cs).

- **Startup:** a `RuntimeInitializeOnLoadMethod` creates the component when the scene
  starts, so no scene wiring is needed.
- **Mirror camera:** a second camera copies the main camera's pose (the Cinemachine-driven
  camera on the robot). It renders to a fixed 640x360 `RenderTexture`, so the Game view
  is untouched.
  - It renders on demand with `RenderPipeline.SubmitRenderRequest`, not as an enabled
    camera and not on `WaitForEndOfFrame`. That keeps the stream going when the editor
    is unfocused or the Game view is hidden.
- **Video encoding:** the texture is read back at 25fps and converted to top-down BGR24.
  A background thread VP9-encodes each frame with `VP9Codec` (libvpx's realtime encoder at
  speed 9, on up to 4 threads) and sends it with `RTCPeerConnection.SendVideo`. Each
  frame's RTP timestamp comes from the time it was captured, so a slow encode doesn't
  make the video run slow. Every 5 seconds the console shows the encoded frame rate, the
  time per frame and the bitrate.
- **Audio:** a `GameAudioTap` component goes beside the scene's `AudioListener`. Unity
  passes the final game mix through its `OnAudioFilterRead`. The tap downmixes it to mono
  16-bit PCM in 20ms frames. A background thread Opus-encodes the frames and sends them
  with `RTCPeerConnection.SendAudio`.
- **Signaling:** a small in-process `HttpListener` serves the browser page and answers
  `POST /offer`.

## Speed

Unity runs SIPSorcery.VP9's netstandard2.1 build on its Mono runtime. That build has no
SIMD, so it is slower than on .NET 8 and later. Steady-state encode times on an i9-10900
(speed 9, about 1 Mbit/s):

| Size | Threads | Release code optimisation | Debug code optimisation |
|---|---|---|---|
| 640x360 | 2 | 21 ms | 85 ms |
| 640x360 | 4 | 15 ms (the example: 25fps) | 57 ms (17fps) |
| 960x540 | 4 | 35 ms | 160 ms |
| 960x540 | 8 | 27 ms | 111 ms |

- **Switch the editor to Release.** The editor starts in Debug code optimisation by
  default. There the attached debugger stops Mono's JIT from optimising, and the encoder
  runs about 4x slower. The example then streams at about 17fps and logs a warning. The
  bug icon at the right of the editor's status bar switches to Release. (Only the
  editor has been tested, not player builds.)
- **Changing the size:** set `WIDTH` and `HEIGHT` at the top of `WebRTCVideoSource.cs`, and
  `VP9_THREADS` for more threads. Keep the time a frame, shown in the console every
  5 seconds, under 40ms for 25fps.

## Files

| File | Purpose |
|---|---|
| `setup.ps1` | Builds the plugins into a template project and copies the files below into it. |
| `Assets/Scripts/WebRTCVideoSource.cs` | The capture, encode and WebRTC code, plus the browser page. |
| `Assets/Editor/SIPSorcerySceneSetup.cs` | Places the robot and music in the template's scene. |
| `Assets/Editor/AutoPlaySmokeTest.cs` | Starts play mode without the editor window, for testing. Safe to delete. |

## Notes

- **Opus only:** the audio track offers Opus and no fallback, because every WebRTC browser
  supports Opus. If PCMU were also offered, SIPSorcery's answer would list the static
  payload ID first, and PCMU would be sent at telephone quality.
- **Microsoft.Extensions versions:** Unity 6000.5 and later ship their own
  `Microsoft.Extensions.*` assemblies (v8.0, in `Editor\Data\BCLExtensions`). These
  always win over copies in `Assets/Plugins` at compile time. SIPSorcery's netstandard2.1
  build references the same 8.0 packages (see `src/Directory.Packages.props`). If it
  referenced the 10.x ones, every script would fail to compile with CS1705.
- **Run in background:** `Application.runInBackground = true` is essential. Without it,
  the player loop suspends when the editor loses focus. That happens exactly when you
  switch to the browser to click Connect, so the video freezes.
- **Upgrading a project:** Unity 6000.6 moves `com.unity.learn.iet-framework` to 6.x,
  which renames the namespace `Unity.Tutorials.Core.Editor` to `Unity.Tutorials.Editor`.
  - For a new project, Unity's script updater rewrites the template's two tutorial
    scripts by itself while it creates the project.
  - For a project made by an older editor, accept the editor's offer to update the
    scripts. Otherwise the errors stop every script in the project from compiling,
    including this example's. Or fix the `using` lines in
    `Assets/Tutorials/Styles/ApplyCustomThemeHelper.cs` and
    `Assets/Tutorials/Settings/Editor/TutorialCallbacks.cs` by hand.
- **Editor log noise:** the console message "Unable to join player connection multicast
  group" is Unity's own player discovery and is harmless.
- **Overlay UI:** screen-space overlay UI (the collectible counter) renders to the
  screen, not to the mirror camera, so it does not appear in the stream.
- **ReadPixels:** capture uses synchronous `ReadPixels` for simplicity. Switch to
  `AsyncGPUReadback` if the main-thread stall matters in a heavier scene.
