# Test card: a SIPSorcery Softphone plugin that answers with video

A plugin for the [SIPSorcery Softphone](../../../src/Softphone/desktop/README.md):
calls you don't answer get a moving test card as video, and the caller hears their own voice
back. The card has colour bars, a grey ramp, a dial that ticks once a frame (a dropped frame
skips a tick) and a clock to the millisecond (compare it with this PC's clock for the delay).
The caller's video is counted as it arrives.

It's the smallest plugin that sends and receives video. The softphone doesn't encode or decode
a plugin's video: it sends the plugin's encoded frames on as RTP, and passes the caller's to it
as they arrive. So the plugin brings its own encoders: here SIPSorcery's managed VP8, VP9 and
H.264 encoders (`SIPSorcery.VP8`, `SIPSorcery.VP9` and `SIPSorcery.H264`), with no native
libraries. How plugins work, and the pipe's messages:
[PLUGINS.md](../../../src/Softphone/desktop/PLUGINS.md#video).

> `SIPSorcery.H264` is a port of OpenH264 for educational use: H.264 is covered by patents, and
> it's built here from source, never shipped as a package. See its
> [README](../../../src/Codecs/SIPSorcery.H264/README.md) before using it in anything you
> distribute.

## Running it

1. In the softphone's Settings, under **Plugins**, turn on **Let plugins answer calls for me**.
2. Run the plugin:

   ```
   dotnet run
   ```

3. Back in Settings, **Allow** *Test card*. Calls you don't answer in 20 s (you can change
   that there) now go to it, and so can a ringing call: **Send to Test card**.

A video call gets the test card in VP8, VP9 or H.264, whichever the caller's phone lists first
(the softphone's iPhone app, and many SIP video phones, do only H.264; browsers do all three). An audio call gets the echo
alone. The plugin's console says which, or why there's no video.

While it has a call, the call's card shows how many frames have gone each way, with **Take
over** to talk to the caller yourself. Their video shows at once; your camera starts off, as
when you answer without video, until **Start video**.

| Option | |
|---|---|
| `--profile <name>` | The softphone profile to answer for (`default` unless the softphone was started with `--profile`). |
| `--size <width>x<height>` | The test card's size, even numbers (640x480 by default). |

It reconnects by itself when the softphone restarts, and stops with Ctrl+C.

## Trying it on one PC

Two softphones, the second calling the first with video
([the softphone's testing switches](../../../src/Softphone/desktop/README.md)):

```
Softphone.exe --port 5080 --profile b --fake-media --plugins 3
TestCard.exe --profile b
Softphone.exe --port 5070 --profile a --fake-media --video --dial sip:b@127.0.0.1:5080 --hangup-after 30
```
