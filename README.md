![](https://github.com/sipsorcery-org/sipsorcery/actions/workflows/sipsorcery-core-win.yml/badge.svg) 
![](https://github.com/sipsorcery-org/sipsorcery/actions/workflows/sipsorcery-core-ubuntu.yml/badge.svg) 
![](https://github.com/sipsorcery-org/sipsorcery/actions/workflows/sipsorcery-core-mac.yml/badge.svg) 
![](https://github.com/sipsorcery-org/sipsorcery/actions/workflows/examples-core-win.yml/badge.svg) 

## License

![License](https://img.shields.io/badge/license-BSD%203--Clause%20%2B%20BDS-red) ![Use prohibited in Israel](https://raw.githubusercontent.com/sipsorcery-org/sipsorcery/refs/heads/master/img/israel-ban.svg)

**BSD 3-Clause License with an explicit prohibition on use by entities contributing to Israeli occupation or genocide.**

For full license see [LICENSE](https://github.com/sipsorcery-org/sipsorcery?tab=License-1-ov-file).

**The SIPSorceryMediaFFmpeg library is licensed separately under GNU LGPL v2.1 see [License](https://github.com/sipsorcery-org/sipsorcery/tree/master/src/SIPSorceryMedia.FFmpeg/LICENSE)**
 
## SIPSorcery Repository Overview

This repository is the home of the **SIPSorcery** project - a comprehensive real-time communications library for .NET that enables developers to add VoIP and WebRTC capabilities to their applications. The project consists of multiple packages and extensive examples to help you get started quickly.

### Core Packages

| Package | Version | Downloads | Description | README |
|---------|---------|-----------|-------------|---------|
| **SIPSorcery** | [![NuGet](https://img.shields.io/nuget/v/SIPSorcery.svg)](https://www.nuget.org/packages/SIPSorcery) | [![NuGet](https://img.shields.io/nuget/dt/SIPSorcery.svg)](https://www.nuget.org/packages/SIPSorcery) | Core library with SIP, WebRTC, RTP, ICE, STUN, and SDP support | [README](src/SIPSorcery/README.md) |
| **SIPSorceryMedia.Abstractions** | [![NuGet](https://img.shields.io/nuget/v/SIPSorceryMedia.Abstractions.svg)](https://www.nuget.org/packages/SIPSorceryMedia.Abstractions) | [![NuGet](https://img.shields.io/nuget/dt/SIPSorceryMedia.Abstractions.svg)](https://www.nuget.org/packages/SIPSorceryMedia.Abstractions) | Interfaces for audio/video encoders and device access | [README](src/SIPSorceryMedia.Abstractions/README.md) |
| **SIPSorceryMedia.Windows** | [![NuGet](https://img.shields.io/nuget/v/SIPSorceryMedia.Windows.svg)](https://www.nuget.org/packages/SIPSorceryMedia.Windows) | [![NuGet](https://img.shields.io/nuget/dt/SIPSorceryMedia.Windows.svg)](https://www.nuget.org/packages/SIPSorceryMedia.Windows) | Windows-specific audio capture and playback and video capture | [README](src/SIPSorceryMedia.Windows/README.md) |
| **SIPSorceryMedia.FFmpeg** | [![NuGet](https://img.shields.io/nuget/v/SIPSorceryMedia.FFmpeg.svg)](https://www.nuget.org/packages/SIPSorceryMedia.FFmpeg) | [![NuGet](https://img.shields.io/nuget/dt/SIPSorceryMedia.FFmpeg.svg)](https://www.nuget.org/packages/SIPSorceryMedia.FFmpeg) | Cross-platform media support using FFmpeg | [README](src/SIPSorceryMedia.FFmpeg/README.md) |

### Video Codec Ports

The packages below are ongoing attempts to port a number of C based video codecs. While none of the efforts are yet deemded production ready the idea is that they will eventually make the reliance on FFmpeg optional.

Some performance measurements of the various codecs can be found [below](#video-pipeline-capacity).

| Package | Version | Downloads | Description | README | [1080p FPS](#video-pipeline-capacity) (decode / encode) |
|---------|---------|-----------|-------------|---------|---------|
| **SIPSorcery.VP8** | [![NuGet](https://img.shields.io/nuget/v/SIPSorcery.VP8.svg)](https://www.nuget.org/packages/SIPSorcery.VP8) | [![NuGet](https://img.shields.io/nuget/dt/SIPSorcery.VP8.svg)](https://www.nuget.org/packages/SIPSorcery.VP8) | C# port of VP8 codec from [libvpx](https://chromium.googlesource.com/webm/libvpx) | [README](src/Codecs/SIPSorcery.VP8/README.md) | 25.6 / 11.9 |
| **SIPSorcery.VP9** | [![NuGet](https://img.shields.io/nuget/v/SIPSorcery.VP9.svg)](https://www.nuget.org/packages/SIPSorcery.VP9) | [![NuGet](https://img.shields.io/nuget/dt/SIPSorcery.VP9.svg)](https://www.nuget.org/packages/SIPSorcery.VP9) | C# port of VP9 codec from [libvpx](https://chromium.googlesource.com/webm/libvpx) | [README](src/Codecs/SIPSorcery.VP9/README.md) | 64.9 / 43.6 |
| **SIPSorcery.AV1** |  |  | C# ports of the AV1 decoder and realtime encoder from [libaom](https://aomedia.org/blog%20posts/Libaom-v3_15-is-now-available/) - thanks to [@lostmsu](https://github.com/lostmsu) for the encoder | [README](src/Codecs/SIPSorcery.AV1/README.md) | — / 28.6 |
| **SIPSorcery.H264** |  |  | C# port of Cisco's [OpenH264](https://github.com/cisco/openh264) codec. ***Note that H264 is still patent constrained in some jurisdictions.*** This port is provided for demonstration purposes only. | [README](src/Codecs/SIPSorcery.H264/README.md) | 74.3 / 88.9 |

### Demo Softphone

A fully featured Windows and Web softphone application ([README](src/Softphone/README.md)). Web version available for GitHub users to experiment with [here](https://www.sipsorcery.com/softphone/).

<p>
  <img src="https://raw.githubusercontent.com/sipsorcery-org/sipsorcery/refs/heads/master/img/softphonev2-1.png" alt="Softphone Screenshot 1" width="49%">
  <img src="https://raw.githubusercontent.com/sipsorcery-org/sipsorcery/refs/heads/master/img/softphonev2-2.png" alt="Softphone Screenshot 2" width="49%">
</p>

### Examples

This repository includes **[70+ example projects](examples/)** demonstrating various SIP and WebRTC scenarios:

- **[SIP Examples](examples/SIPExamples/)** - Basic calling, transfers, DTMF, registration, and more ([README](examples/SIPExamples/README.md))
- **[WebRTC Examples](examples/WebRTCExamples/)** - Video streaming, data channels, signaling patterns ([README](examples/WebRTCExamples/README.md))
- **[SIP Scenarios](examples/SIPScenarios/)** - Call transfers, load testing, complex call flows ([README](examples/SIPScenarios/README.md))
- **[WebRTC Scenarios](examples/WebRTCScenarios/)** - Advanced WebRTC use cases ([README](examples/WebRTCScenarios/README.md))
- **[Softphone](examples/Softphone)** - Original WPF based softphone ([README](examples/Softphone/README.md))
- **[OpenAI](examples/OpenAIExamples/)** - Example applications for interacting with OpenAI's Realtime WebRTC and SIP end points ([README](examples/OpenAIExamples/GetStarted/README.md))

---

## What Is It?

**This fully C# library can be used to add Real-time Communications, typically audio and video calls, to .NET applications.**

The diagram below is a high level overview of a Real-time audio and video call between Alice and Bob. It illustrates where the `SIPSorcery` and associated libraries can help.

![Real-time Communications Overview](https://raw.githubusercontent.com/sipsorcery-org/sipsorcery/refs/heads/master/img/sipsorcery_realtime_overview.png)

**Supports both VoIP ([get started](#getting-started-voip)) and WebRTC ([get started](#getting-started-webrtc)).**

**Some of the protocols supported:**

 - Session Initiation Protocol [(SIP)](https://tools.ietf.org/html/rfc3261),
 - Real-time Transport Protocol [(RTP)](https://tools.ietf.org/html/rfc3550),
 - Web Real-time Communications [(WebRTC)](https://www.w3.org/TR/webrtc/), **as of 26 Jan 2021 now an official IETF and W3C specification**,
 - Interactive Connectivity Establishment [(ICE)](https://tools.ietf.org/html/rfc8445),
 - SCTP, SDP, STUN and more.

**Media End Points - Audio/Video Sinks and Sources:**

 - The main `SIPSorcery` library does not provide access to audio and video devices or native codecs. Two separate library packages can be used depending on the runtime target:
   - [SIPSorceryMedia.Windows](src/SIPSorceryMedia.Windows): A Windows specific library that provides audio capture and playback. 
   - [SIPSorceryMedia.FFmpeg](src/SIPSorceryMedia.FFmpeg/): A cross platform library that can be used for high performance video codecs using PInvoke and [FFmpeg](https://ffmpeg.org/).

 - This library includes audio codecs G711, G722, G729 and, thanks to [Concentus](https://github.com/lostromb/concentus), OPUS.
 - A C# port of the VP8 video codec is available at [SIPSorcery.VP8 directory](src/Codecs/SIPSorcery.VP8/). The advantage of the VP8 .NET port is it allows video streaming with NO native dependencies required.
 - High performance native video codecs (VP8, VP9, H264, H265 and AV1) are available via the [SIPSorcery FFmpeg](src/SIPSorceryMedia.FFmpeg/) package which in turn depends on [FFmpeg](https://ffmpeg.org/) being available at runtime. These video codecs (H264 is the fastest) can be used to stream 4k video at 30fps on a typical Windows machine. See [Video Pipeline Capacity](#video-pipeline-capacity) below for some benchmarking results.

## Installation

The library should work with .NET Framework >= 4.6.1 and all .NET Core and .NET versions. See [SIPSorcery.csproj](src/SIPSorcery/SIPSorcery.csproj) for the library target frameworks. The demos originally targeted .NET Core 3.1. Before running a demo, check its own `.csproj` file for the framework version it requires. The library is available via NuGet.

````bash
dotnet add package SIPSorcery
````

With Visual Studio Package Manager Console (or search for [SIPSorcery on NuGet](https://www.nuget.org/packages/SIPSorcery/)):

````ps1
Install-Package SIPSorcery
````

**FFmpeg Install**

See [SIPSorcery FFmpeg readme](src/SIPSorceryMedia.FFmpeg/README.md).

For Windows the easiest option is:

````ps1
winget install "FFmpeg (Shared)" --version 8.1
````

## Documentation

Class reference documentation and articles explaining common usage are available at [https://sipsorcery-org.github.io/sipsorcery/](https://sipsorcery-org.github.io/sipsorcery/).

## Getting Started VoIP

The simplest possible example to place an audio-only SIP call is shown below. This example relies on the Windows specific `SIPSorceryMedia.Windows` library to play the received audio and only works on Windows (due to lack of .NET audio device support on non-Windows platforms).

````bash
dotnet new console --name SIPGetStarted --framework net10.0 --target-framework-override net10.0-windows10.0.17763.0
cd SIPGetStarted
dotnet add package SIPSorcery
dotnet add package SIPSorceryMedia.Windows
# Paste the code below into Program.cs.
dotnet run
# If successful you will hear a "Hello World" announcement.
````

````csharp
string DESTINATION = "music@iptel.org";
        
Console.WriteLine("SIP Get Started");

var userAgent = new SIPSorcery.SIP.App.SIPUserAgent();
var winAudio = new SIPSorceryMedia.Windows.WindowsAudioEndPoint(new SIPSorcery.Media.AudioEncoder());
var voipMediaSession = new SIPSorcery.Media.VoIPMediaSession(winAudio.ToMediaEndPoints());

// Place the call and wait for the result.
bool callResult = await userAgent.Call(DESTINATION, null, null, voipMediaSession);
Console.WriteLine($"Call result {(callResult ? "success" : "failure")}.");

Console.WriteLine("Press any key to hangup and exit.");
Console.ReadLine();
````

The [GetStarted](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/SIPExamples/GetStarted) example contains the full source and project file for the example above.

The three key classes in the above example are described in dedicated articles:

 - [SIPTransport](https://sipsorcery-org.github.io/sipsorcery/articles/transport.html),
 - [SIPUserAgent](https://sipsorcery-org.github.io/sipsorcery/articles/sipuseragent.html),
 - [RTPSession](https://sipsorcery-org.github.io/sipsorcery/articles/rtpsession.html).

The [examples folder](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/SIPExamples) contains sample code to demonstrate other common SIP/VoIP cases.

## Getting Started WebRTC

The WebRTC specifications do not include directions about how signaling should be done (for VoIP the signaling protocol is SIP; WebRTC has no equivalent). The example below uses a simple JSON message exchange over web sockets for signaling. Part of the reason the `Getting Started WebRTC` is longer than the `Getting Started VoIP` example is the need for custom signaling.

The example requires two steps:

 - Run the `dotnet` console application,
 - Open an HTML page in a browser on the same machine.

 The full project file and code are available at [WebRTC Get Started](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/WebRTCExamples/WebRTCGetStarted).


**Step 1:**

````bash
dotnet new console --name WebRTCGetStarted
cd WebRTCGetStarted
dotnet add package SIPSorcery
dotnet add package SIPSorcery.VP8
# Paste the code below into Program.cs.
dotnet run
````

````csharp
using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using SIPSorcery.Media;
using SIPSorcery.Net;
using Vpx.Net;
using WebSocketSharp.Server;

namespace demo
{
    class Program
    {
        private const int WEBSOCKET_PORT = 8081;

        static void Main()
        {
            Console.WriteLine("WebRTC Get Started");

            // Start web socket.
            Console.WriteLine("Starting web socket server...");
            var webSocketServer = new WebSocketServer(IPAddress.Any, WEBSOCKET_PORT);
            webSocketServer.AddWebSocketService<WebRTCWebSocketPeer>("/", (peer) => peer.CreatePeerConnection = () => CreatePeerConnection());
            webSocketServer.Start();

            Console.WriteLine($"Waiting for web socket connections on {webSocketServer.Address}:{webSocketServer.Port}...");
            
            Console.WriteLine("Press any key exit.");
            Console.ReadLine();
        }

        private static Task<RTCPeerConnection> CreatePeerConnection()
        {
            var pc = new RTCPeerConnection(null);

            var testPatternSource = new VideoTestPatternSource(new VP8Codec());

            MediaStreamTrack videoTrack = new MediaStreamTrack(testPatternSource.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly);
            pc.addTrack(videoTrack);

            testPatternSource.OnVideoSourceEncodedSample += pc.SendVideo;
            pc.OnVideoFormatsNegotiated += (formats) => testPatternSource.SetVideoSourceFormat(formats.First());

            pc.onconnectionstatechange += async (state) =>
            {
                Console.WriteLine($"Peer connection state change to {state}.");

                switch(state)
                {
                    case RTCPeerConnectionState.connected:
                        await testPatternSource.StartVideo();
                        break;
                    case RTCPeerConnectionState.failed:
                        pc.Close("ice disconnection");
                        break;
                    case RTCPeerConnectionState.closed:
                        await testPatternSource.CloseVideo();
                        testPatternSource.Dispose();
                        break;
                }
            };

            return Task.FromResult(pc);
        }
    }
}
````

**Step 2:**

Create an HTML file, paste the contents below into it, open it in a browser that supports WebRTC and finally press the `start` button.

````html
<!DOCTYPE html>
<head>
    <script type="text/javascript">
        const WEBSOCKET_URL = "ws://127.0.0.1:8081/"

        var pc, ws;

        async function start() {
            pc = new RTCPeerConnection();

            pc.ontrack = evt => document.querySelector('#videoCtl').srcObject = evt.streams[0];
            pc.onicecandidate = evt => evt.candidate && ws.send(JSON.stringify(evt.candidate));

            ws = new WebSocket(document.querySelector('#websockurl').value, []);
            ws.onmessage = async function (evt) {
                var obj = JSON.parse(evt.data);
                if (obj?.candidate) {
                    pc.addIceCandidate(obj);
                }
                else if (obj?.sdp) {
                    await pc.setRemoteDescription(new RTCSessionDescription(obj));
                    pc.createAnswer()
                        .then((answer) => pc.setLocalDescription(answer))
                        .then(() => ws.send(JSON.stringify(pc.localDescription)));
                }
            };
        };

        async function closePeer() {
            await pc?.close();
            await ws?.close();
        };

    </script>
</head>
<body>

    <video controls autoplay="autoplay" id="videoCtl" width="640" height="480"></video>

    <div>
        <input type="text" id="websockurl" size="40" />
        <button type="button" class="btn btn-success" onclick="start();">Start</button>
        <button type="button" class="btn btn-success" onclick="closePeer();">Close</button>
    </div>

</body>

<script>
    document.querySelector('#websockurl').value = WEBSOCKET_URL;
</script>
````

**Result:**

If successful the browser should display a test pattern image.

The [examples folder](https://github.com/sipsorcery-org/sipsorcery/tree/master/examples/WebRTCExamples) contains sample code to demonstrate other common WebRTC cases.

## Video Pipeline Capacity

Video processing — and encoding in particular — is generally the bottleneck in most real-time communications libraries. The original goal of the SIPSorcery library was to support 1080p video at 30 frames per second.

In June 2026, the SIPSorcery command line tool (`dotnet tool install -g SIPSorcery.Cli`, the `sipsorcery` command) was conceived to test various SIP, ICE, WebRTC, and benchmarking scenarios. The benchmarking has revealed that, thanks to the capabilities of the [FFmpeg](https://ffmpeg.org/) project (and the various libraries it in turn wraps), the SIPSorcery library running on a typical Windows machine with the H264 video codec is capable of processing 4K video at over 30fps and 1080p at over 100fps.

Sample test results are shown below. They were generated with [`run-video-bench.ps1`](src/SIPSorcery.Cli/benchmarks/run-video-bench.ps1), which drives two CLI commands (see the [benchmarks README](src/SIPSorcery.Cli/benchmarks/README.md) for the details):

- `sipsorcery webrtc video-bench` times one encoder or decoder alone, in-process, as fast as it will go. It gives the encode and decode tables: each figure is the maximum rate of that component on its own, so they are not achievable together in one call.
- `sipsorcery webrtc loopback` runs a real WebRTC session in one process. It gives the WebRTC pipeline table: the transport ceiling with no codec, and the maximum rate an app can send at (encode), receive at (decode), or do both in a full call.

The `h264.net` columns are the managed [H.264 port](src/Codecs/SIPSorcery.H264/), which is for educational use only and is never packaged, so the published tool leaves it out; the script builds the CLI from source with it to measure it. It picks its threads (a slice each) by frame size: 1 up to 640x480, 2 above that, 3 above 1280x960, and 4, OpenH264's most, from 1080p on a machine with more than 8 processors. That's the table libwebrtc has for OpenH264 but leaves off, running it on one thread. Its frame skipping is off so that it encodes every frame as the other encoders do, and its decoder gets the same FFmpeg (libx264 Constrained Baseline) clip as the FFmpeg H264 decoder.

The `vp9.net` columns are the managed [VP9 port](src/Codecs/SIPSorcery.VP9/) of libvpx, which is in the published tool. It follows libwebrtc's set-up of libvpx VP9, CBR at cpu-used 7 with row multi-threading, on threads it picks by frame size: 2 at 480p, 4 at 720p, 8 at 1080p and 16 from 1440p (no more than the processors), where libwebrtc stops at 4 for native libvpx. Its decoder gets the same FFmpeg (libvpx-vp9) clip as the FFmpeg VP9 decoder. FFmpeg's VP9 encoder runs on every core at cpu-used 8 with row multi-threading, so it does less work per frame than `vp9.net` does.

### Machine

| CPU | Cores | Logical processors | Memory |
| --- | --- | --- | --- |
| Intel(R) Core(TM) i9-10900 CPU @ 2.80GHz | 10 | 20 | 31.8 GB |

### Results

_All measurements are maximum frames per second (FPS). For real-time communications a frame rate of 30 FPS is suitable._

**Encode** (the encoder alone):

| Preset | H264 (ffmpeg) | VP8 (ffmpeg) | VP9 (ffmpeg) | H265 (ffmpeg) | AV1 (ffmpeg) | VP8 (vp8.net) | H264 (h264.net) | VP9 (vp9.net) | AV1 (av1.net) |
|---|---|---|---|---|---|---|---|---|---|
| 480p | 889.2 | 310.8 | 170.7 | 177.6 | 130 | 226.6 | 287.6 | 102.1 | 123.2 |
| 720p | 344.4 | 111.3 | 95.9 | 82 | 58.6 | 127.4 | 136.8 | 58.7 | 43.1 |
| 1080p | 184.2 | 52 | 48.2 | 48.2 | 28.3 | 79.5 | 88.9 | 43.6 | 28.6 |
| 1440p | 104.3 | 40.8 | 28.6 | 30.8 | 15.6 | 52.3 | 45.9 | 28.1 | 17.6 |
| 4k | 48.7 | 31.4 | 13.9 | 14 | 7.6 | 22.6 | 23.2 | 12.2 | 7.6 |

**Decode** (the decoder alone, on a pre-encoded clip):

| Preset | H264 (ffmpeg) | VP8 (ffmpeg) | VP9 (ffmpeg) | H265 (ffmpeg) | AV1 (ffmpeg) | VP8 (vp8.net) | H264 (h264.net) | VP9 (vp9.net) |
|---|---|---|---|---|---|---|---|---|
| 480p | 2134.8 | 844.6 | 951.5 | 999.4 | 530.3 | 708.2 | 468.2 | 321.5 |
| 720p | 794.9 | 287.1 | 433.7 | 457.4 | 183.3 | 234.7 | 166.3 | 132 |
| 1080p | 389.1 | 121.6 | 200.8 | 252.3 | 183.1 | 99.9 | 74.3 | 64.9 |
| 1440p | 184.8 | 68.5 | 117.4 | 149.9 | 100.6 | 54.9 | 38.2 | 36.7 |
| 4k | 87.6 | 30.7 | 52.5 | 78.3 | 69.6 | 22.4 | 19.1 | 17 |

**WebRTC pipeline** (H264 with the ffmpeg encoder and decoder, over a real WebRTC session in one process):

| Preset | Transport (no codec) | Send (encode) | Receive (decode) | Full call (encode + decode) |
|---|---|---|---|---|
| 480p | 5502.4 | 728.7 | 981 | 728 |
| 720p | 2168.5 | 292.8 | 651 | 273 |
| 1080p | 1259.5 | 165.5 | 291 | 144 |
| 1440p | 679.5 | 97 | 185 | 78 |
| 4k | 425.2 | 44.4 | 84 | 39 |

Transport sends pre-encoded frames flat out with no codec. Send encodes live and the receiver discards the frames, the case for an app that only sends. Receive decodes a pre-encoded stream, the case for an app that only receives. Full call does both. Receive and full call are the highest rates (to within 5%) at which no more than 2% of frames are lost or fail to decode. Both ends run on the one machine, so a one-way figure also carries the other end's (small) transport cost.

_Generated 2026-11-27 23:25 for av1.net, H265, AV1 and the WebRTC pipeline; the VP8 columns re-measured 2026-11-28 22:37 (`-Codecs vp8,vp9`), the H264 columns 2026-11-28 23:02 (`-Codecs h264,vp9`, after the h264.net thread defaults changed), with their 480p row at 3 runs a point, and the VP9 columns 2026-11-29 15:18 (`-Codecs vp9`, after vp9.net's row multi-threading); duration 6s/run, otherwise 1 run(s)/point._
