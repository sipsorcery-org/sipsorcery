# Softphone v2 on iOS – plan

How to bring the softphone ([../desktop](../desktop/README.md), [../web](../web/README.md)) to the
iPhone, and later the iPad. It was written on 7 December 2026 from the desktop and web code, an
analysis of the SIPSorcery library run on this PC, and Apple's and Microsoft's documentation
(linked where used). Where a fact couldn't be confirmed it says so.

**Where it's got to** (10 December 2026): phase 0 is done, on GitHub's runners alone (section 6):
signed builds have reached the iPhone through TestFlight since 9 December. Phase 1 is done: a
Release build on an iPhone 14 (iOS 27.2) calls the desktop softphone (through sipsorcery.com, the
media straight across the Wi-Fi) with two-way G.722 over SDES-SRTP under CallKit, and the call
carries on with the phone locked. Over a 5½-minute call on screen and a 1½-minute one locked for
40 s of it: about 12.5% of a core (11% locked or in the background, 29% in the busiest second),
thermal state nominal, memory flat, nothing lost. See [README.md](README.md) for the app. Phase 2,
the video spike, decided on 10 December that **video is native**: a page in a WKWebView can't
link to the app on cellular alone ([Video: native](#video-native)). How native video behaves in
Picture in Picture, locked and through a cellular call, and its battery against FaceTime, are
still being measured.

## Summary

- **Recommendation: a .NET for iOS app (`net11.0-ios`, plain UIKit, no MAUI) that shows the same
  `wwwroot` page in a WKWebView, with SIPSorcery doing SIP in C#, as the desktop does with
  WebView2.** It reuses the whole page and most of the desktop's C# host. CallKit, PushKit and the
  audio session are C# against Apple's APIs, which .NET for iOS binds.
- **What changes from the desktop is media.** On the desktop the page does all of it. On an iPhone,
  incoming calls arrive by VoIP push, every VoIP push must be reported to CallKit, and CallKit's
  audio session interrupts WebKit's, which runs in a separate process; Apple's developer support
  calls WKWebView and CallKit "architecturally incompatible". So **audio has to be native**: C#,
  with Apple's voice-processing I/O unit for echo cancellation, and a jitter buffer SIPSorcery
  doesn't have yet. **Video is native too** (VideoToolbox, which also gives Picture in Picture), as
  phase 2's spike on an iPhone decided: the desktop's relay into the page needs a network link
  between the app and its own web view, and on cellular alone iOS gives it none.
- **The library is in good shape for iOS.** No `Reflection.Emit`, no P/Invoke, and an AOT compile
  of all of it (with BouncyCastle, DnsClient and Concentus) gave one warning, in a server-side
  WebSocket logger the phone doesn't use. What needs work is networking: DNS through the system
  resolver, IPv6-only (NAT64) networks, and restarting sockets after the app was suspended.
- **Incoming calls need a server.** A suspended app can't hold a registration, so the SIP server
  has to keep it and wake the phone with a VoIP push. sipsorcery-servers2 has the pieces (the
  registrar, the application server, the registration agent for other providers); it needs
  RFC 8599 push parameters on bindings, a wait for the phone to wake, and a small APNs sender.
- **Building needs macOS, though not necessarily a Mac of your own.** This PC compiles the C# of an
  iOS app, but packaging, AOT and signing need Xcode. GitHub's macOS runners (free for this public
  repository) can build, sign and upload to TestFlight. What only a Mac at hand gives is installing
  over a cable with a debugger, Instruments (for CPU and battery) and Apple's NAT64 test network,
  which make the first two phases much quicker. Current Xcode needs an Apple-silicon Mac (M1 or
  later).
- **First phase:** an audio call from an iPhone to the desktop softphone, from a bare app with one
  button, built in Release on a real phone, with native audio under CallKit. **Second:** the video
  spike, relayed into a WKWebView and native, measured side by side, and the decision on where
  video lives: native.
- **Biggest risks:** native audio is new code (a jitter buffer, loss concealment, the page's audio
  features moved to C#); native video's views kept under the page's layout; slow test rounds with
  no Mac at hand; the push
  server; calls over mobile networks (carrier NAT with no TURN or media relay, and IPv6-only
  networks).

## What there is to build on

**The page** (`desktop/wwwroot`, about 10,400 lines of JS plus `styles.css`) is the whole UI, and
it already has a phone layout: at 500 px and under, the web softphone's "On a phone" layout (see
[../web/README.md](../web/README.md#what-works-and-what-doesnt-yet)), with 44 px buttons, 16 px
text fields so iOS doesn't zoom, `100dvh`, and a ⋯ More menu for the controls that don't fit. It
talks to its host through `chrome.webview.postMessage` and a `message` event, in four places
(`util.js`, `app.js`, `golive.js`, `netinput.js`); the web build already proves a stand-in for that
object works (`web/host.js`).

**The C# host** (`desktop/*.cs`, about 6,400 lines):

| Part | Lines | On iOS |
|---|---|---|
| `Phone.cs`, `MediaRelay.cs`, `StreamLog.cs`, `TextPeerConnection.cs`, `Contacts.cs`, `History.cs`, `Settings.cs`, `LiveStream.cs`, `LibraryLog.cs` | ~4,500 | No Windows APIs: shared as they are, in a common project. |
| `Accounts.cs` | 343 | Shared, with its DPAPI calls behind a password store (Keychain on iOS). |
| `MainForm.cs` | 817 | Its message switch (~550 lines, the page ↔ `Phone` bridge) moves to the shared project; the WinForms and WebView2 setup stays desktop-only. |
| `NetInput.cs` | 406 | Desktop only (a WHIP listener for OBS or ffmpeg). |
| `Program.cs`, `SingleInstance.cs`, `TrayIcon.cs`, `WindowPlacement.cs` | ~290 | Desktop only. |

**The library** targets `netstandard2.0` up to `net10.0`; an iOS app built on `net11.0-ios` takes
its `net10.0` assembly. See [Library readiness](#4-library-readiness-for-ios) for what was checked.

## 1. App architecture

Three ways to build it:

| | A. .NET for iOS + WKWebView + C# | B. Native Swift UI, SIPSorcery as the engine | C. The page alone, SIP.js in WKWebView |
|---|---|---|---|
| UI | The shared page, in a WKWebView | Written again in SwiftUI | The shared page |
| SIP | SIPSorcery in C# (UDP, TCP, TLS, WS) | SIPSorcery in C#, called from Swift | SIP.js, over WSS only |
| Media | Native audio and video (see [Media](#2-media-on-ios)) | Native | WebKit's WebRTC only, whose audio CallKit interrupts |
| CallKit, PushKit | C#, through .NET for iOS's bindings | Swift | Not without native code |
| Reuse of the page | Nearly all; a messaging shim and some iOS-only CSS | None | All |
| Reuse of the C# host | Most (the table above) | The SIP and call logic, behind a C ABI | None |
| Calls plain SIP phones and PBXs | Yes, as the desktop does | Yes | Only through a server that converts WebRTC media (the web softphone turns RTP/AVP offers down) |
| Incoming calls when closed | Yes, with push | Yes, with push | No |
| Languages and toolchains | C# (+ the page's JS) | Swift and C#, and a C boundary between them | JS (+ a native shell anyway) |

**A** is the desktop's design moved over: the page is the UI, C# is the phone. Its cost is the
iOS host itself (CallKit, PushKit, the audio session, the Keychain) and whatever media the page
can't keep (next section). Everything SIP the desktop has learned, its transfer handling, SRTP
fallbacks, diagnostics, history and contacts, comes along.

**B** gives the most native feel (system controls, Dynamic Type, VoiceOver as iOS users expect it)
and puts media in native views with no WebKit in the way. But it means writing the UI again in
SwiftUI, and keeping two UIs in step from then on. SIPSorcery would have to be compiled with
NativeAOT into a static library with `[UnmanagedCallersOnly]` exports for Swift to call, which is
possible but makes every call, event and string cross a hand-written C boundary. A variant, a
native UIKit UI written in C#, avoids the boundary but still rewrites the UI. Neither is worth it
while the page works; B is the fallback if WKWebView turns out unusable for the UI itself, which
nothing suggests.

**C** is the web softphone in an app. It's what a phone's browser already gives (see the web
README's "On a phone": calls out work from a page kept open). Wrapped in an app, with the `audio`
background mode, a call it placed could carry on locked. But it can't receive calls when the app
isn't open: that takes PushKit, which takes CallKit, which interrupts WebKit's audio (next section).
It only speaks SIP over WSS with WebRTC media, and Apple rejects apps that are little more than a
website (guideline 4.2, minimum functionality). It's useful for demos, not as the app.

**MAUI or plain .NET for iOS.** The UI is one web view, so MAUI's layouts and controls would go
unused, while adding start-up time and size, and a layer between us and the WKWebView settings that
matter here (the media capture permission delegate, the URL scheme handler, the message handler).
A plain `net11.0-ios` UIKit app with one `WKWebView` is less code: the bridge is a
`WKScriptMessageHandler` and `EvaluateJavaScript`, about what `MainForm` does with WebView2. MAUI's
`HybridWebView` would do the same job with less control: on iOS it serves the page through a
`WKURLSchemeHandler` at `app://0.0.0.1/` and passes messages through a script message handler
([its iOS handler](https://github.com/dotnet/maui/blob/main/src/Core/src/Handlers/HybridWebView/HybridWebViewHandler.iOS.cs)),
which a plain app can do with the same two WebKit APIs. Nobody has published MAUI's start-up or size
cost against a plain app; it would have to be measured, and there's no reason to. An Android app
later would be its own small host (`net11.0-android` and Android's WebView) over the same shared
C#, so MAUI doesn't buy that either. Every API needed is bound in .NET for iOS: CallKit, PushKit,
`AVAudioSession`, `AVAudioEngine.SetVoiceProcessingEnabled`, the VoiceProcessingIO audio unit,
VideoToolbox, the WebKit message and scheme handlers and the media capture permission delegate,
and the Keychain (`SecRecord`). Only Swift-only APIs aren't.

**Recommendation: A, as a plain `net11.0-ios` app.** Not `net10.0-ios`, although .NET 10 is the
LTS release, for two reasons:

- **The runtime.** From .NET 11 (released 10 November 2026), iOS apps run on CoreCLR: ahead-of-time
  compiled (ReadyToRun) in Release, with an interpreter always there for anything that wasn't. On
  `net10.0-ios` they run on Mono's full AOT, which has no interpreter by default and fails at run
  time on code it didn't precompile. Microsoft says CoreCLR is generally faster than Mono, without
  numbers ([.NET 11 release notes](https://github.com/dotnet/macios/wiki/.NET-11-release-notes),
  [MAUI moves to CoreCLR](https://devblogs.microsoft.com/dotnet/dotnet-maui-moves-to-coreclr-in-dotnet-11/)).
- **Support.** The Apple workloads follow MAUI's support policy, not the runtime's: support for 10
  ends 11 May 2027, for 11 on 9 May 2028 ([MAUI support policy](https://dotnet.microsoft.com/platform/support/policy/maui)).
  Each workload release binds one Xcode, and Apple requires a new Xcode for uploads every spring,
  so the app moves up a .NET version about once a year regardless.

`net11.0-ios` apps need iOS 15 or later (net10's minimum is 12.2). NativeAOT (`PublishAot`) is a
supported option for a plain iOS app too, smaller and quicker to start, but has no managed debugger
and no interpreter; the library's clean AOT analysis (below) keeps it open for later.

## 2. Media on iOS

### The desktop's relay in WKWebView

On the desktop, `MediaRelay` makes a local `RTCPeerConnection` to the page and passes encoded RTP
between it and the SIP call; the page captures, cancels echo, encodes, decodes and renders. What
carries over to WKWebView (written before phase 2; what it found is at the end of this section):

Some of this comes from WebKit's source (its main branch, December 2026), which can be ahead of
what iOS ships.

- **WebRTC is there.** `RTCPeerConnection` and `getUserMedia` work in an app's WKWebView (capture
  since iOS 14.3). The app still needs the Info.plist strings and gets the OS prompt once; WebKit
  then asks again per site unless the app's `WKUIDelegate` grants capture itself (iOS 15+). Set
  `allowsInlineMediaPlayback` and no `mediaTypesRequiringUserActionForPlayback`, or WebRTC media may
  not play ([media capture permission](https://developer.apple.com/documentation/webkit/wkuidelegate/webview(_:requestmediacapturepermissionfor:initiatedbyframe:type:decisionhandler:))).
- **A secure origin.** A page served by a `WKURLSchemeHandler` counts as secure for `getUserMedia`
  (fixed in WebKit in 2021), if its URL has a host and no port: `app://localhost/`, not
  `app://localhost:8080/` ([WebKit bug 220184](https://bugs.webkit.org/show_bug.cgi?id=220184),
  [bug 259304](https://bugs.webkit.org/show_bug.cgi?id=259304)). `https` can't be used: WKWebView keeps
  that scheme to itself. The desktop serves the page as `https://softphone.app/`; the iOS host
  serves the same files from the app bundle as `app://localhost/`.
- **ICE between the app and its own web view.** WebKit's WebRTC ignores loopback interfaces, so the
  page never offers 127.0.0.1, and until capture is granted its host candidates are mDNS names. Once
  the page has the camera or microphone, it offers its real addresses. The relay works if the page's
  checks reach our side's host candidates (the phone's own Wi-Fi or cellular address) and SIPSorcery
  takes the page as a peer-reflexive candidate (`RtpIceChannel`, RFC 8445 7.2.5.3.1), as it does with
  browsers now. Phase 2 found it works on Wi-Fi and not on cellular alone (below). With no network
  interface up at all (airplane mode, no Wi-Fi), the page has no candidates and there's no relay.
  SIPSorcery's own mDNS resolver must not be used on iOS: multicast needs a restricted entitlement.
  ([WebKit network.h](https://github.com/WebKit/WebKit/blob/main/Source/ThirdParty/libwebrtc/Source/webrtc/rtc_base/network.h))
- **Local network privacy.** Loopback is exempt and so is traffic WebKit originates. Whether our
  replies to the page's own Wi-Fi address count as local network traffic isn't documented; if they
  do, a user who refuses the local network prompt loses the relay on Wi-Fi.
- **Codecs.** H.264 and H.265 are encoded and decoded in hardware (VideoToolbox, in WebKit's GPU
  process); VP8 is software both ways; VP9 is decoded in hardware where the chip can; AV1 decoding
  is hardware on iPhone 15 Pro and later. H.264 first, as on the desktop, keeps the work in hardware.
- **Four processes.** RTP from the app goes over loopback to WebKit's networking process (which
  owns WebRTC's sockets), then its web content process (JavaScript, libwebrtc, SRTP), then its GPU
  process (capture, the hardware codecs, audio output).
- **In the background**, WebKit mutes the page's microphone unless the app has the `audio`
  background mode; with it, capture carries on with the screen off (seen working on iOS 17.5; WebKit
  closed the bug in October 2024; nobody has published a test on iOS 26 or 27). The camera always
  pauses while the page is hidden ([WebKit commit](https://github.com/WebKit/WebKit/commit/b3e3f37253),
  [bug 233419](https://bugs.webkit.org/show_bug.cgi?id=233419)).
- **CallKit is the problem.** WebKit plays and captures audio in its GPU process, with its own
  audio session, which the app's `AVAudioSession` doesn't control. When CallKit activates the
  call's audio session, it interrupts WebKit's: developers report `NotReadableError`, no audio and
  grey video. Apple's developer support (November 2024): WKWebView and CallKit are
  "architecturally incompatible", and an app that must receive calls in the background, which
  means CallKit, "can't/shouldn't really use WKWebView" for its media
  ([forum 767949](https://developer.apple.com/forums/thread/767949)).

So **audio can't stay in the page.** Every VoIP push must be reported to CallKit, so every incoming
call when the app is closed is a CallKit call, and CallKit's audio session interrupts the page's.
Apple's other suggestion, ringing with ordinary alert notifications and keeping CallKit out, loses
what makes it a phone call: the lock-screen call screen, hold when a cellular call is answered,
headset buttons, and the system knowing a call is up. (Element X rings with CallKit and ends the
CallKit call before its web media starts; Apple called that "potentially viable". It leaves the
call outside CallKit once answered, with the same losses.)

**Video in the page had to prove itself, and didn't.** In phase 2 the page's camera and decoding
did keep going under CallKit, on screen, on Wi-Fi. But the link between the app and its page needs
an address both ends can reach, and WebKit won't use loopback. With Wi-Fi off, the page and the
app had only the phone's cellular address, and the page's checks never arrived: a UDP datagram the
app sends to its own cellular address (`pdp_ip0`, `pdp_ip1`) doesn't come back, where one to its
Wi-Fi address (IPv4 or IPv6) does. So away from Wi-Fi a video call through the page would have no
video, and nothing in the app can change that. Feeding the page some other way (WebCodecs, fed
through the scheme handler) would drop WebRTC from the page, and with it the reason for the relay.

### Audio: native, in C#

- **Session.** `AVAudioSession` category `PlayAndRecord`, mode `VoiceChat` (or `VideoChat` on a
  video call), with Bluetooth HFP allowed (`allowBluetoothHFP`, the iOS 26 name for
  `allowBluetooth`). With CallKit the app configures the session but never activates it: CallKit
  does, and calls `provider(_:didActivate:)`, where audio starts; `didDeactivate` stops it. Some
  developers have seen `didActivate` not arrive at all (iOS 18.4.1, iOS 27 betas; Apple says
  fixed in 27 beta 5), so the app needs a fallback after a timeout.
- **Echo cancellation.** The voice-processing I/O unit (`kAudioUnitSubType_VoiceProcessingIO`), or
  `AVAudioEngine` with voice processing enabled on its input node, which gives echo cancellation,
  noise suppression and gain control, as the browser's does on the desktop.
- **Codecs.** SIPSorcery has G.711, G.722 and G.729, and Opus through Concentus (a managed port of
  libopus). Opus is what the desktop and browsers send first. AudioToolbox has Opus too
  (`kAudioFormatOpus`, iOS 11+), but no documented way to tell its decoder a packet was lost, so it
  can't conceal loss, which RTP needs ([forum 699929](https://developer.apple.com/forums/thread/699929),
  unanswered since 2022); nor can it decode FEC, or be told to put FEC in or what loss to expect.
  So Concentus. G.711 and G.722 came first (phase 1); Opus is offered first since 13 December 2026
  ([Opus](#opus)).

#### Opus

On 13 December 2026 the phone called the desktop over 5G through the desktop's Cloudflare relay
over TCP, with an uplink down to about 48 kbit/s at times. G.722 needs 105–110 kbit/s through a
relay over TCP, most of it per-packet overhead (about 120 bytes a packet). So the phone now offers
Opus first (`OpusAudio.cs`; the README's *Opus* has what it does and logs): 16 kHz, 24 kbit/s,
20 ms packets, in-band FEC. When the far end's reports show 3% loss or more, or a round trip
over 500 ms or doubled, the packets get longer (40, then 60 ms) at 20 kbit/s, which brings the
uplink through the relay to about 44 and 36 kbit/s. FEC does nothing over TCP, which loses nothing;
it helps over UDP, direct or through the relay.

Concentus against a speech-like signal on the PC (Release, tiered compilation off), ms per second
of audio: encode at complexity 0 3.0–3.4, 2 3.5, 5 6.8–7.1, 8 12.3–12.6; decode 0.67, FEC decode
0.66–0.69, concealment 0.67–0.69; paced, a frame every 20 ms at complexity 5, 18.3. G.722 on the same
PC: encode 2.1, decode 1.75, paced 5.2–5.4. So Opus at complexity 5 costs about 3½ times G.722's
encode; on the phone, where paced G.722 is 14.5 ms/s, perhaps 20–50 ms/s, 2–5% of a core. Not yet
measured on the phone: the bench (*Time the audio work*) has Opus lines for the next build, and
complexity 5 can come down if it shows. Everything at 16 kHz is SILK alone. On the lost frames, with a tenth
lost, FEC gave 10–16 dB SNR (by the loss it's set for) against concealment's 5½–7. Below 20 kbit/s Concentus puts no
FEC in at wideband, so 20 is the lowest it goes.

Checked on a PC with the phone's own audio code (a harness around `CallAudio`, `OpusAudio` and
the jitter buffer) against the desktop softphone, both ways: Opus at payload type 111 each way,
the page hearing it with nothing concealed; with a tenth of each side's audio dropped, the
desktop's reports moved the phone to 40 then 60 ms packets within 14 s of answering, the page heard it
throughout, and the phone made up 186 of the desktop's 196 lost packets from FEC. A phone or
desktop that doesn't offer Opus still gets G.722.

Not done: DTX (silence still sends packets; it would save more on the uplink, but needs comfort
noise and the jitter buffer to tell silence from loss); and SIPSorcery's answer carries the
offer's fmtp back rather than its own, so when the desktop offers, the phone's `maxplaybackrate`
never reaches it (the library's, not the phone's).
- **What the browser gave for free.** The page's WebRTC stack has a jitter buffer, packet-loss
  concealment and clock drift correction (NetEQ). SIPSorcery has none: a native audio path needs
  an adaptive jitter buffer with concealment (Opus has its own; G.711 needs one) and resampling
  between the codec's rate and the hardware's. This is the largest new piece of media code.
- **Routing.** The earpiece by default for an audio call, the speaker by default for video;
  `overrideOutputAudioPort(.speaker)`; Bluetooth headsets and AirPods through HFP; the system's
  route picker (`AVRoutePickerView`) in place of the page's speaker and microphone menus, since the
  page can't pick an iOS route (`setSinkId` isn't in WebKit). CallKit's own call screen has the same
  speaker button and they must agree.
- **Interruptions.** A cellular call, Siri or an alarm interrupt the session; CallKit holds our
  call when the user answers a cellular one, and our hold has to follow (`CXSetHeldCallAction`).
- **What moves from the page to C# with it.** Mute and privacy mode (the host closes or silences
  the microphone), the level bars (the host sends levels a few times a second), music on hold (the
  page's own tune, made the same way in C#, `QuietAudio.cs`; the library's music file,
  `Macroform_-_Simplicity.raw`, was the other choice), and DTMF to the far end (already C#,
  through the call's media). The desktop plays no local keypad tones, so neither does the phone.
  Test mic and Play a sound, the Audio bars test source, and Go live's mix are left out on the
  phone (hidden) for now. The page keeps drawing all of them; only where the sound comes from
  changes.

### Video: native

**Decided in phase 2** (10 December 2026: an iPhone 14 on iOS 27.2 against the desktop softphone's
test pattern on the same Wi-Fi, TestFlight builds 17.1 to 21.1). The spike built both ways: **2a**
a cut-down page in a WKWebView at `app://localhost/`, fed by `MediaRelay` with video only, and
**2b** native. The page can't link to the app on cellular alone (above), so video is native. 2a
has been taken out of the app; it's in the history of
[PR 2001](https://github.com/sipsorcery-org/sipsorcery/pull/2001).

On Wi-Fi, on screen, under CallKit, both worked:

| An iPhone 14, the desktop sending its test pattern | Page (2a) | Native (2b) |
|---|---|---|
| Calls measured | Three, of 1:01, 1:02 and 0:19 | One, of 0:11 |
| Their video | 1280×720 at 30 fps; WebKit decodes in 4–5 ms, its jitter buffer 12–24 ms | 960×540 at 28.8 fps (the desktop still ramping up); decoded in hardware in 1.9 ms (95% within 3.3) |
| Arriving in the app → on the screen | 24–31 ms median (95% within 27–43) | 20 ms (95% within 22) |
| Audio arriving → heard | 71–91 ms | 91 ms |
| The picture ahead of the sound | 41–65 ms | 71 ms |
| Our camera | 720×1280 at 30 fps, 1.4 Mbit/s, WebKit encoding in 8.7 ms | 720×1280 at 30 fps, 1.48 Mbit/s, VideoToolbox encoding in 11.8 ms |
| CPU: the app / the whole phone | 22–29% of a core / about 2.1 cores | 29.5% of a core / about 2.1 cores |
| Thermal state | Nominal | Nominal |

An audio call on the same phone takes the app 12–16% of a core and the whole phone about 1.1 cores.
So video costs about one more core of the whole phone either way; what differs is where the work
is done (WebKit's processes, or Apple's media services), not how much. The whole-phone figure
includes whatever else the phone is doing (68–151% of a core idle on screen), so it's rough.

- **How native is built** (`NativeReceive.cs`, `NativeSend.cs`, `NativeVideo.cs`). Theirs:
  SIPSorcery's whole H.264 access units (`OnVideoFrameReceived`) become length-prefixed NALs in a
  `CMBlockBuffer` that CoreMedia allocates (one built over a managed array without
  `AssureMemoryNow` is never allocated, and every frame fails with -12707), with the format
  description from SPS and PPS; a `VTDecompressionSession` decodes them in real time, and each
  picture goes on an `AVSampleBufferDisplayLayer` (its `sampleBufferRenderer`) as soon as it's
  decoded, with no jitter buffer. Ours: the front camera at 720p from `AVCaptureSession` (portrait,
  not mirrored) into a `VTCompressionSession` (H.264 Constrained Baseline, low-latency rate control,
  no frame reordering), sent as Annex B with SPS and PPS before each keyframe, timed from the
  camera's clock. Their PLI or FIR forces a keyframe (one a second at most). In phase 3 the views go
  under a transparent web view, placed where the page says its stage, tiles and self view are.
- **Our video's rate follows the far end's RTCP reports** (`shared/VideoRate.cs`, since 12
  December 2026). It was a fixed 1.5 Mbit/s, and the first cellular calls (5G with a weak signal:
  Cloudflare's speed test gave an upload of tens to a few hundred kbit/s, a second's latency at
  rest and up to 20 s under load) lost 77–96% of it, with the sound queued behind it. Now it starts
  at 300 kbit/s (as libwebrtc does) and goes from each report's loss and round trip (from our last
  sender report): down to just under what got through when over 10% is lost, down when the round
  trip says packets are queueing, up 25% (10% near a recent limit) when it's clear. Below
  900 kbit/s the encoder is made smaller (540×960, then 360×640, then 180×320; VideoToolbox scales
  the camera's frames to it) and below 300 runs at 15 fps; at the bottom (100 kbit/s), still
  losing, video pauses for 10 s and tries again, backing off to a minute, so the sound keeps the
  uplink. Against a simulated 300 kbit/s uplink with a 5 s queue the sound came 0.2 s late and
  lost 0.1%, against 4.9 s and 63% at the fixed rate. The log's `native video:` lines give each
  change and why, and what it's aiming at every few seconds.
  The first calls over 5G with it (13 December 2026), relaying over TCP, measured a 15.9 s round
  trip from the very first report: taken as the best of the minute, it hid the queue, and the rate
  went up (300 → 375 kbit/s). Over TCP nothing is ever lost, so the round trip is all there is to
  go by. Now the best counts for no more than 500 ms (no path's own round trip is longer; a
  satellite's is about 600 ms), and a second's queue sends video to the bottom at once (it was
  2 s). Against simulated TCP-like uplinks that lose nothing (ten runs each) the sound's delay
  came down from 1.4 s to 0.7 s at 200 kbit/s, and from 0.9 s to 0.3 s at 400 kbit/s starting with
  3 s queued; the other links' results are unchanged. A link that falls below what the sound
  alone needs (60 kbit/s in a 60–400 swing) still queues seconds: only a lighter codec helps there.
  Still to try on the phone: whether VideoToolbox makes the smaller sizes (the log says if it made
  another). The desktop's page has the same problem the other way: it caps its
  camera at 1.5 Mbit/s and hears nothing of the far end's reports (its
  [DESIGN.md](../desktop/DESIGN.md)).
- **H.264 only, from the phone.** VP8 peers would need vp8.net's software decoder (and encoder),
  which costs far more battery than hardware H.264: offer H.264 only from the phone at first. The
  repo's managed OpenH264 port must not ship; SIPSorcery.VP9 is too heavy to encode on a phone.
- **Picture in Picture**: `AVPictureInPictureVideoCallViewController` (iOS 15+) shows the far end on
  the same display layer, and starts by itself on leaving the app
  ([adopting PiP for video calls](https://developer.apple.com/documentation/avkit/adopting-picture-in-picture-for-video-calls)).
  The camera keeps running (`isMultitaskingCameraAccessEnabled`, iOS 16+): an app built with the
  iOS 18 SDK or later with the `voip` background mode has that on iPhone and iPad without a special
  entitlement ([isMultitaskingCameraAccessSupported](https://developer.apple.com/documentation/avfoundation/avcapturesession/ismultitaskingcameraaccesssupported)).
  The page could do neither: leaving the app stopped our camera and hid theirs.
- **Lip sync.** Native shows a picture as soon as it's decoded, about 70 ms before the sound that
  came with it is heard. That's within what goes unnoticed (sound up to about 125 ms behind the
  picture, ITU-R BT.1359), and native can close it, which the page couldn't: hold each picture for
  the audio's delay (the jitter buffer's level and the output latency), for example on the display
  layer's timebase.
- **Still to measure** on the phone: Picture in Picture on leaving the app, locking, a cellular
  call, the camera off and on, whether the desktop shows the phone's camera upright, the
  glass-to-glass delay from the pattern's clock, and 30 minutes on battery against FaceTime.

### CPU and battery

Things that cost more on a phone than on the desktop:

- **Video.** The phone's hardware codecs do the coding, in Apple's media services. In phase 2 a
  video call took about one more core of the whole phone than an audio call, through the page and
  natively alike ([Video: native](#video-native)); 30 minutes on battery against FaceTime is still
  to measure.
- **Managed crypto.** SIPSorcery's SRTP uses BouncyCastle's AES. BouncyCastle's fast AES uses x86
  AES-NI only; on ARM64 it's its table-based managed engine. Cheap for audio, worth measuring for
  video at 1–2 Mbit/s each way. If it shows, SRTP's AES-CM could use `System.Security.Cryptography`
  (Apple's CommonCrypto, hardware AES).
- **Managed codecs** under AOT (Concentus, and vp8.net if VP8 is ever needed). Concentus's encode
  is about 3½ times G.722's on a PC ([Opus](#opus)); on the phone, to be measured.
- **What isn't precompiled.** On `net11.0-ios` a method ReadyToRun didn't compile runs in the
  interpreter, much more slowly. That's a slow path rather than a crash, so the profiles must show
  the hot paths (SRTP, codecs, the relay) compiled. CoreCLR uses the ARM64 SIMD and AES instructions
  where code asks for them; BouncyCastle doesn't on ARM.

How it's measured: Instruments on the Mac (Time Profiler, Energy Log, the thermal state), and on
the phone a 30-minute call at fixed brightness noting battery, `ProcessInfo.ThermalState` and
frame rates, with the same call in FaceTime as a reference. On the oldest iPhone to be supported.
With no Mac at hand (section 6), the app measures itself: its own CPU time (`getrusage`) and the
thermal state logged every second, alongside the frame rates and the battery over the same call.

**Where phase 1's CPU goes** (10 December 2026). A G.722 call on an iPhone 14 takes 12–15% of a
core: the send thread 4.2–4.8%, the thread pool (what arrives) 3.3–6.5%, the main thread 1.9–2.4%,
Apple's I/O thread 0.9%. That looked like 15 times the PC, whose harness timed the send thread's
work at 0.3–0.45% of a core. It isn't our code, or the runtime: the phone runs work that comes in
20 ms bursts at a low clock, and a UDP send to the Wi-Fi costs a lot of kernel time.

- **Not the interpreter.** The same call on NativeAOT, where nothing can be interpreted, costs the
  same (11.9% of a core, the send thread 4.7%, in build 14.2.1; 11.9% and 4.8% on CoreCLR in
  build 12.1). crossgen2 run with the iOS build's options precompiles every method on the audio
  path, and ReadyToRun code runs within about 25% of the JIT's best on a PC.
- **Done all at once, our code runs as fast as on the PC.** The bench's send path at the
  user-interactive quality of service: resampling 0.68, G.722 encode 1.89, SRTP 0.13, a UDP send
  0.28 ms per second of audio. The PC's G.722 encode is 1.7.
- **Done as a call does it, it's 8 times slower.** The same G.722 encode, one 20 ms frame every
  20 ms, costs 14.5 ms/s on the phone even at user-interactive, 15.1 at default (the call's
  threads' quality of service) and 31 at background (the efficiency cores). In the call it's 14.6.
  On a PC the same pacing costs 3.7 against 1.7. Between bursts the phone drops its cores to a low
  clock, and a burst of a few hundred microseconds ends before they speed up; work that runs
  for a while gets the full clock, at any quality of service but background. This is iOS saving
  battery, and it means "% of a core" on an iPhone measures time at a low clock, not energy. It's
  not ours to fix. (The send thread could join the audio I/O thread's workgroup, which tells iOS
  its deadline; that would make it faster, but not cheaper.)
- **Half the send thread is the kernel sending to the Wi-Fi.** In the call, `SendAudio` takes 449
  µs a packet, of which SRTP is 22 and the kernel about 400 (the send thread's kernel time is 2.0%
  of a core of its 4.2%). The bench sending to the LAN a packet every 2 ms agrees: 17.5 ms/s at
  default unconnected, 18.5 as SIPSorcery's `RTPChannel` does it (so the library adds nothing),
  and 8.3 on a connected socket. A connected socket would save about 1% of a core in an audio call,
  and more with video's packet rates; that's a change to `RTPChannel` (Darwin refuses `sendto` with
  an address on a connected UDP socket, so it would have to `Send`).
- **The rest.** The thread pool's RTP handler (decoding, the jitter buffer) is 1.4% of a core and
  SRTP 0.1%; the remainder varied from 1.7% to 4.4% between calls and includes the readings' own
  sampling, once a second. The main thread is about 2% even with the screen off at the ear;
  changing only what changed on the screen four times a second (build 15.1.1) made no difference
  that shows.

| ms per second of audio (iPhone 14, NativeAOT) | user-interactive | default | background |
|---|---|---|---|
| G.722 encode, a second's worth at once | 1.89 | 1.88 | 18.0 |
| G.722 encode, a frame every 20 ms | 14.5 | 15.1 | 31.0 |
| UDP send to the LAN, a packet every 2 ms | 12.3 | 17.5 | 20.2 |
| the same, as `RTPChannel` does it | 12.1 | 18.5 | 19.4 |
| the same, on a connected socket | 4.6 | 8.3 | 9.1 |
| a multiply-add chain, ns a step (the clock) | 0.97 | 0.97 | 4.63 |

The app measures this itself: `Steps.cs` times each step of a call as it runs, `ThreadCpu.cs`
splits each thread's CPU between our code and the kernel, `RuntimeCheck.cs` lists what CoreCLR
interprets, and `Bench.cs` (the same file runs on a PC) times each step alone, at once and in
bursts, at three qualities of service. README, *Measuring the CPU*, has the steps. Mono isn't an
option on .NET 11 (NETSDK1242).

## 3. Incoming calls and the background

### The rules

- **Every VoIP push must ring.** A VoIP push (PushKit) wakes or launches the app. An app built
  with the iOS 13 SDK or later must report a new incoming call to CallKit (`reportNewIncomingCall`)
  before its push handler returns. If it doesn't, iOS kills it (crash code `0xbaadca11`, checked
  about 7 s after delivery), and after repeated failures (about 5 in 24 h, per Apple's developer
  support; undocumented) stops delivering its VoIP pushes. The rule still holds in iOS 26 and 27:
  the iOS 26 SDK removed the last exemption. iOS 26.4 added a push callback with
  `PKVoIPPushMetadata.mustReport`, but Apple hasn't said when that's false, so the app reports every
  push. A push for a call the caller has already given up on is still reported, then ended at once
  ("Your app must report the call; it does not have to answer it"). A cancel goes over the app's
  own connection, never as a second VoIP push. The `unrestricted-voip` entitlement that once
  avoided this has had no new grants since iOS 16.
  ([PKPushType.voip](https://developer.apple.com/documentation/pushkit/pkpushtype/voip),
  [forum 817976](https://developer.apple.com/forums/thread/817976),
  [mustReport](https://developer.apple.com/documentation/pushkit/pkvoippushmetadata/mustreport))
- **A suspended app holds nothing open.** It can't keep a SIP registration or a socket alive: the
  VoIP keep-alive (`setKeepAliveTimeout`) worked on iOS 4 to 9 only. Idle in the background, the
  app is suspended within seconds. ([forum 767949](https://developer.apple.com/forums/thread/767949))
- **During a call** the app keeps running, locked or not, because of the active audio session
  (background mode `audio`); `voip` is the mode PushKit needs. ([forum 798090](https://developer.apple.com/forums/thread/798090))
- **The lock screen** shows the system's call screen. An audio call answered there stays on it;
  the user unlocks and taps to reach the app, which can't bring itself forward. A call reported
  with video asks for Face ID and then opens the app.
- **Not needed here:** `reportNewIncomingVoIPPushPayload` (iOS 14.5) is for end-to-end encrypted
  services whose server can't tell a call from a message; a SIP server knows. Local Push
  Connectivity (`NEAppPushProvider`) is for Wi-Fi networks with no internet, named by SSID.

### What the phone does

1. While the app runs, it registers each account over TLS (or TCP), and adds RFC 8599 push
   parameters to its Contact: `pn-provider=apns`, `pn-param=<team id>.<bundle id>.voip`,
   `pn-prid=<the PushKit device token>`.
2. When it's suspended its connection drops, but the server keeps the binding (its expiry, not the
   connection, decides).
3. A call comes in at the server: it sends a VoIP push to the device with who's calling and whether
   it's video, then waits for the phone to register again.
4. The phone wakes, reports the call to CallKit at once from the push (the lock screen rings), and
   starts SIP: transport up, REGISTER.
5. The server sees the new registration and forks the INVITE to it. The app matches it to the
   CallKit call. If the user already pressed Answer, it answers as soon as the INVITE is there;
   if the INVITE never comes (the caller gave up first) it ends the CallKit call as missed after a
   few seconds.

### The push

What the app reads from a push (`ios/CallCenterPush.cs`), and what the server's side has to keep
to. `ios/push-test/send-voip-push.cs` sends the same, for trying the phone's half without the
server.

- **Headers**: as below (`apns-push-type: voip`, `apns-topic: <bundle id>.voip`, priority 10,
  `apns-expiration: 0`).
- **Payload**: `{"sip": {"call-id": "…", "from": "sip:alice@example.com", "name": "Alice",
  "to": "sip:bob@sipsorcery.com", "video": false}}`. Every field is optional; the call screen
  shows the name (and the address) until the INVITE's From replaces it.
- **`call-id` is the Call-ID of the INVITE the server will send to this phone** once it has
  registered again. The app makes every incoming call's CallKit ID from its Call-ID, so the push
  and its INVITE are one CallKit call whichever arrives first, and a push for a call already
  ringing (the app was open) adds nothing. A server that can't know the Call-ID leaves it out, and
  the app takes the next INVITE as the push's call.
- **The phone registers again on every push**, even one that looks registered: the server pushed
  because it couldn't reach it on its connection.
- **A registration with push asks for a week** (`Expires: 604800`, `Phone.PushExpirySeconds`, the
  longest sipsorcery.com gives). A suspended app can't refresh its registration, so it has to
  outlast the time between uses; the phone registers again whenever it's opened or pushed. A phone
  neither opened nor called for a week drops off until it's next opened. Once a registrar has
  answered without Feature-Caps, the account's own expiry is used again.
- **No push to cancel a call**: iOS would make the app ring it. If the caller gives up before the
  phone has registered, the server sends nothing, and the app ends the CallKit call as unanswered
  10 s after registering (30 s after the push at most). An INVITE already sent is cancelled with a
  CANCEL as usual. A call the user declined on the lock screen before its INVITE came gets
  486 Busy Here when it does.
- **The registrar says it does push** with `Feature-Caps: *;+sip.pns="apns"` (RFC 8599) in its 2xx
  to a REGISTER with pn- parameters. The app logs it either way, so a shared log shows whether a
  server will wake the phone.

### What the server needs

The server side is sipsorcery-servers2, its own repository (proxy, registrar, application server,
registration agent, web portal; .NET, on Kubernetes). It has no push support yet:

- **Registrar**: keep the `pn-*` parameters with a binding (the contact URI is stored already),
  allow push bindings a long expiry, and treat a push binding whose connection has gone as alive.
- **Application server**: when a call is for an account with a push binding whose connection has
  gone, ask for a push, wait (up to ~10 s) for that device's new registration from the registrar's
  shared store, then ring it alongside any other bindings. A binding whose connection is still up
  (the app is open) is rung directly, with no push. RFC 8599 describes this as the proxy's job; here
  the application server already routes calls to bindings, so it fits there.
- **A push sender**: a small service holding the APNs key, kept apart from the SIP servers as the
  password key is. APNs is HTTP/2 over TLS 1.2+ to `api.push.apple.com` (or
  `api.sandbox.push.apple.com` for development-signed builds; TestFlight and App Store builds use
  production), `POST /3/device/<token>`, with `apns-push-type: voip`, `apns-topic: <bundle id>.voip`,
  priority 10 and `apns-expiration: 0`; payload up to 5,120 bytes. Token auth: an ES256 JWT signed
  with the `.p8` key, carrying its key ID and the team ID, renewed every 20 to 60 minutes
  ([token-based connection](https://developer.apple.com/documentation/usernotifications/establishing-a-token-based-connection-to-apns)).
  The same service could later send Android's FCM pushes.
- **Other SIP providers**: a phone can only be woken by a server that knows its push token. For an
  account at another provider, sipsorcery.com's registration agent can hold the registration with
  that provider (it does this already for providers configured on an account) and the call is
  then pushed like any other. Without that, an account at another provider can only take calls
  while the app is open.

### Backgrounded or locked

| Situation | What happens |
|---|---|
| App open, idle | Registered, takes calls directly (CallKit still shows them, so the system knows a call is up). |
| App in the background, idle | Suspended within seconds; the server keeps the push binding; calls arrive by push. |
| A call, then home button or lock | The call goes on (CallKit, audio session). With video, Picture in Picture keeps both ways going while unlocked (native video; phase 2 checks it on the phone). The green call indicator returns to the app. |
| Locked, a call comes in | CallKit's full-screen incoming call; answering an audio call starts audio without unlocking, and the app's UI needs an unlock and a tap. A video call asks for Face ID, then opens the app. |
| After a reboot, before the first unlock | iOS may or may not launch the app for a push (undocumented, inconsistent). If it does, the Keychain can't be read yet, so the app reports the call and fails it ("unlock your phone"). |
| Wi-Fi to cellular mid-call | The SIP connection and RTP addresses change; the call needs a re-INVITE with the new address (or an ICE restart on a WebRTC leg). Not in the library yet. |

## 4. Library readiness for iOS

Checked on this PC:

- **No dynamic code.** SIPSorcery has no `Reflection.Emit`, `DynamicMethod`, `Expression.Compile`,
  `Activator.CreateInstance`, `XmlSerializer`, `BinaryFormatter` or P/Invoke.
- **Trim and AOT analyzers** (the library built for `net10.0` with `IsAotCompatible=true`): one
  warning, IL3050 for `Enum.GetValues(Type)` in `net/SDP/SDPAudioVideoMediaFormat.cs:54` (use
  `Enum.GetValues<T>`).
- **A NativeAOT compile of the whole library** (a probe app with SIPSorcery and
  SIPSorceryMedia.Abstractions rooted, so every method is compiled, and warnings shown per call site
  for the dependencies too): one warning, IL2026 in SIPSorcery.WebSocketSharp's `LogData.ToString`
  (`StackFrame.GetMethod`), which only the WebSocket server channel uses; the phone doesn't listen
  for WebSockets (`SIPClientWebSocketChannel` uses .NET's `ClientWebSocket`). BouncyCastle 2.7,
  DnsClient 1.8, Concentus 2.2.2 and CommunityToolkit.HighPerformance gave none.
- **Built for iOS on Windows.** A `net10.0-ios` and `net11.0-ios` library referencing SIPSorcery and
  using CallKit, PushKit, AVFoundation and WebKit built with no warnings; a minimal `net10.0-ios` app
  compiled its C# but, with no Mac, made no `.app` (no AOT, no packaging).

What that doesn't show, and what needs work:

- **The runtime on the phone.** The analysis was NativeAOT's. `net11.0-ios` runs CoreCLR with
  ReadyToRun and an interpreter, so code that wasn't precompiled still runs, slowly (above). In
  phase 1 none of the audio path is interpreted: a call costs the same on NativeAOT, which builds
  too (`-p:SoftphoneRuntime=nativeaot`, an app of 13 MB against 27). (On
  `net10.0-ios`, Mono's full AOT would instead throw "Attempting to JIT compile method ... while
  running in aot-only mode" for a generic instantiation it missed.) Phase 1 runs a Release build on
  a device from its first day either way. BouncyCastle 2.7 isn't marked trimmable, so default
  trimming keeps it whole, and its post-quantum resources add about 3 MB that can't be trimmed
  ([bc-csharp #422](https://github.com/bcgit/bc-csharp/issues/422)).
- **DNS.** `SIPDns` and `STUNDns` use DnsClient with the name servers from
  `NameServer.ResolveNameServers`. On an iPhone that finds none (.NET reads `/etc/resolv.conf`,
  which an app can't, and gets an empty list:
  [DnsClient #143](https://github.com/MichaCo/DnsClient.NET/issues/143)), so `SIPDns` falls back to
  Google's public DNS, as `STUNDns` does for STUN and TURN servers given by name (Settings › Network's
  default is `stun.cloudflare.com`). `RtpIceChannel`'s own `new LookupClient()`, which has no
  fallback, is only for a far end's candidates given by a name that isn't mDNS, and would throw
  there ("List of configured name servers must not be empty").
  Even with the right servers, asking them directly bypasses the system resolver, and with it DNS64
  (IPv6-only networks), VPN and split DNS. Needed: a resolver seam in the library, so on iOS A and
  AAAA lookups go through the system (`Dns.GetHostAddressesAsync`, which uses `getaddrinfo`), and SRV
  and NAPTR through Apple's DNS service API (`DNSServiceQueryRecord`, called from the app). Until
  then the app gives `SIPDns` public resolvers it can reach on any network, since 14 December 2026
  (the next point).
- **IPv6-only networks (NAT64).** App Review guideline 2.5.5 still requires apps to work on an
  IPv6-only network, and the review network is DNS64/NAT64. Apple's networking APIs map IPv4
  literals for you; BSD sockets, which .NET's `Socket` is, don't. An IPv4 address in an SDP `c=`
  line, a Via or a Contact has to be passed through `getaddrinfo` (`AF_UNSPEC`, `AI_DEFAULT`) to get
  the network's synthesised IPv6 address; Apple says never to build `64:ff9b::` addresses by hand.
  iOS may run a CLAT (464XLAT) on cellular and some Wi-Fi, which would hide the problem, but Apple
  doesn't document it, so it can't be relied on
  ([Apple: IPv6](https://developer.apple.com/support/ipv6/), [forum 745506](https://developer.apple.com/forums/thread/745506)).
  .NET doesn't help here: `Dns.GetHostAddresses("192.0.2.1")` parses the literal and returns it
  without calling `getaddrinfo` ([Dns.cs](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Net.NameResolution/src/System/Net/Dns.cs)).
  Needed: an address mapping hook in the SIP channels and RTP sends, which on iOS calls
  `getaddrinfo` itself (a P/Invoke in the app) and caches the answer per network.
  **Written 14 December 2026, not yet tried on a NAT64 network** (the README's
  [IPv6-only networks](README.md#ipv6-only-networks-nat64) has the test):
  - *The library*: `SIPSorcery.Sys.Nat64.Translator`, an `INat64Translator` an app sets (null, the
    default, changes nothing). On an IPv6 or dual-mode socket the SIP UDP, TCP and TLS channels,
    `RTPChannel` (RTP, RTCP, ICE's STUN checks and TURN over UDP) and TURN over TCP and TLS send
    to, or connect to, the IPv6 address it gives for an IPv4 one, and a packet or connection from
    such an address comes up as from the IPv4 address. Everything above the sockets (SDP, ICE
    candidates, SIP headers, TURN's peer addresses) keeps working with IPv4 as on any network.
    `NetServices.GetLocalAddressForRemote` asks through it too, so on such a network the local
    address for an IPv4 server is the phone's IPv6 one.
  - *The app* (`Nat64.cs`): a `Nat64Translator` (shared, with unit tests on RFC 6052's address
    table) that asks `getaddrinfo` (`AI_DEFAULT`), keeps the answers, learns the NAT64 prefix from
    them so media from any IPv4 address is recognised, and forgets it all when a path monitor says
    the network changed. SIP listens dual mode (`Phone`'s `dualStack`, the iPhone only).
  - *SIP's DNS*: DnsClient's servers are Google's and Cloudflare's IPv4 resolvers, reached through
    the NAT64 on such a network, then their IPv6 ones; set again when the network changes. STUN
    and TURN servers are looked up by the system (`STUNDns` asks the OS for A and AAAA first), so
    DNS64 applies there.
  - *sipsorcery.com*: no AAAA record (`sip.sipsorcery.com` is 165.245.201.146), so everything goes
    through the NAT64. The registrar puts the address a REGISTER came from in place of an IP
    literal Contact (and always for TCP and TLS), so calls to the phone go back through the NAT64's
    mapping. An AAAA record, with the servers listening on IPv6, would take the NAT64 out of the
    path for SIP; that's a server change (sipsorcery-servers2), for you to decide.
  - *Left*: plain RTP (no ICE) between the phone on such a network and a far end with IPv4 only:
    the phone's SDP has its IPv6 address, which the far end can't reach, and SIPSorcery only
    latches onto where the media comes from when the SDP address is a private one. A far end
    that does latch gets through: iptel.org's `music@` and `echo@`, which App Review calls
    ([APPSTORE.md](APPSTORE.md#the-demo-and-the-notes-for-app-review)). WebRTC calls have ICE,
    and get through on the NAT64's IPv4 address that STUN finds, or the relay. Also left: SRV
    and NAPTR by the system's resolver (below), and the library's
    `InternetDefaultAddress`, which isn't worked out again after a change of network where
    `NetworkChange` isn't supported.
- **Sockets.** The SIP channels are IPv4 unless made with `IPAddress.IPv6Any` and `useDualMode`
  (the desktop uses `IPAddress.Any`); the iOS host uses dual mode (since 14 December 2026: before
  that the shared `Phone` opened IPv4 channels on the iPhone too). RTP sockets are dual mode by
  default. UDP, TCP and dual-mode sockets, and `NetworkInterface.GetAllNetworkInterfaces` (for host
  candidates), work on iOS as elsewhere.
- **Suspension.** SIPSorcery's receive threads and timers freeze while the app is suspended, and
  iOS may close its sockets. The app shuts the transport down when it goes idle into the background
  and starts it again on a push or on coming forward; the library should notice a dead socket and
  say so rather than spin.
- **NAT on mobile networks.** Plain SIP calls have no ICE in SIPSorcery. A phone on cellular is
  behind carrier NAT, so a call to another NATted phone has no media path unless something relays
  it: TURN for WebRTC legs, or an RTP relay on the server for plain SIP. Today sipsorcery.com relays
  no media. Since 12 December 2026 WebRTC calls have STUN in both apps (Settings › Network, on by
  default) and a Cloudflare TURN relay in both, with the key's API token entered in each
  ([README.md](README.md#calls-over-mobile-data)). The phone got its own the same day: with only
  the desktop relaying, calls to the phone on 5G mostly never connected, not one packet from the
  phone reaching the relay (the desktop's [DESIGN.md](../desktop/DESIGN.md#stun-and-the-relay)).
  In the end the phone's relay should come from the server: sipsorcery.com handing registered accounts short-lived TURN passwords (it would fetch
  them from Cloudflare, holding the key as it holds the APNs key), so the phone gets a relay with
  nothing to enter.
- **BouncyCastle DTLS and SRTP**: managed, analyser-clean. Speed on ARM64 (above) and the DTLS
  handshake's key generation time on call set-up are for the spike to measure.
- **TLS**: SIP over TLS uses `SslStream`, which on iOS by default uses Apple's older Secure
  Transport and stops at TLS 1.2. .NET 10 added a Network.framework backend (TLS 1.3) behind the
  switch `System.Net.Security.UseNetworkFramework`, described for macOS and built for iOS too but
  untried on a phone. TLS 1.2 is enough for SIP today. (DTLS is BouncyCastle's, not `SslStream`.)

## 5. Platform work

- **Info.plist**:
  - `NSMicrophoneUsageDescription`, and `NSCameraUsageDescription` for video.
  - `NSLocalNetworkUsageDescription`: sending UDP or opening TCP to an address on the Wi-Fi's own
    subnet (a PBX, or the desktop softphone on the same Wi-Fi) brings up the local network prompt.
    Routed addresses, cellular, VPN, receiving and accepting don't; nor, by Apple's definition,
    does loopback. A background app whose permission isn't decided yet
    is refused silently, so the app asks in the foreground first
    ([TN3179](https://developer.apple.com/documentation/technotes/tn3179-understanding-local-network-privacy)).
  - `NSContactsUsageDescription` only if the app reads the phone's contacts (its own contacts don't
    need it; importing is later).
  - `UIBackgroundModes`: `voip` (PushKit) and `audio` (keeps a call running).
  - Entitlements: Push Notifications (`aps-environment`). Not multicast
    (`com.apple.developer.networking.multicast`, which Apple grants on request): nothing here needs
    mDNS or broadcast.
- **Passwords in the Keychain.** The desktop keeps them DPAPI-encrypted in its JSON. On iOS each
  account's password is a Keychain generic-password item, readable after the first unlock
  (`kSecAttrAccessibleAfterFirstUnlock`, or its `ThisDeviceOnly` form so it doesn't move to a new
  phone in a backup), which is Apple's advice for something a background launch needs
  ([restricting keychain item accessibility](https://developer.apple.com/documentation/security/restricting-keychain-item-accessibility)).
  `Accounts.cs` gets a password-store interface; the page still never sees a password.
- **Where data goes.** The desktop's `%LOCALAPPDATA%\SIPSorcery\Softphonev2` JSON files (accounts,
  contacts, history, settings, saved diagnostics, the log) go under the app's `Library/Application
  Support/Softphonev2`. Not where the desktop code would put them: on iOS
  `SpecialFolder.LocalApplicationData` is the app's `Documents` folder, the same as `Personal`
  ([Environment.iOS.cs](https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/System.Private.CoreLib/src/System/Environment.iOS.cs)),
  which is meant for the user's own files. So the shared code takes its data folder from the host,
  which on iOS asks `NSFileManager` for Application Support. The log and saved diagnostics are
  excluded from iCloud backup (or kept in `Library/Caches`). The page's own settings stay in
  WKWebView's `localStorage`. There are no profiles on iOS: one copy runs.
- **iOS integration** beyond CallKit, later: calls in the Phone app's Recents (CallKit's
  `includesCallsInRecents`, and handling `INStartCallIntent` when one is tapped), `sip:` and `tel:`
  links, Siri, importing contacts.
- **App Store review** ([guidelines](https://developer.apple.com/app-store/review/guidelines/),
  last updated 16 October 2026). No guideline names CallKit: PushKit's rule is what forces it. What
  applies:
  - 2.1: a working demo account for the reviewers, with the servers up, and something to call (an
    echo or music test address on sipsorcery.com), with notes on how to make a call;
  - 2.5.4: background modes only for what they're for (VoIP is one); 2.5.5: IPv6-only networks;
  - 4.2: more than a repackaged website; CallKit, push and SIP to any phone make that plain;
  - 5.1.1(i): a privacy policy, linked in App Store Connect and inside the app
    (`store/PRIVACY.md`, extended for the push token), and the App Privacy answers;
  - 5.1.1(v): if the app creates accounts (sipsorcery.com guest accounts, as the web softphone
    does), the user can delete the account from inside the app. Signing in with an existing SIP
    account arguably doesn't count;
  - 3.1.3(f): a free app for a VoIP service needs no in-app purchase as long as nothing is sold in it.
- **China.** In 2018 China's telecoms ministry made Apple ask CallKit apps to leave the China
  storefront or drop CallKit. Nothing shows that lifted (reports from 2025 say it still applies),
  but Apple publishes no current statement. LiveCommunicationKit (iOS 17.4+) is the other API Apple
  names for reporting calls, and some vendors use it for China builds, reportedly without a full
  lock-screen call screen. Simplest: leave China out of the first release.
- **Export compliance.** The app carries its own encryption (BouncyCastle for DTLS and SRTP, and
  TLS) as well as Apple's. For phase 0 the answer was *standard encryption algorithms*, with no
  documents asked for, so `Info.plist` sets `ITSAppUsesNonExemptEncryption` to `NO` and builds
  skip the questions. Selling in France, or new kinds of encryption, reopens it.
- **TestFlight**: up to 100 internal testers (App Store Connect users) with no review; up to 10,000
  external testers after a Beta App Review of the first build. A build lasts 90 days
  ([TestFlight overview](https://developer.apple.com/help/app-store-connect/test-a-beta-version/testflight-overview)).
- **Build requirements**: since 28 April 2026 uploads must be built with Xcode 26 and the iOS 26
  SDK ([upcoming requirements](https://developer.apple.com/news/upcoming-requirements/)). Apple
  moves this every spring; an Xcode 27 deadline around April 2027 is likely but not announced.

## 6. Build and tooling

- **What Windows can do**: write and compile all the C#, build the shared projects and the
  `net-ios` libraries (checked above), run the shared C# under unit tests, and work on the page in
  the desktop app or the web build at phone width.
- **What needs macOS and Xcode**, on a Mac or on a GitHub runner: building the `.app` (AOT,
  linking, packaging), for a device or the simulator; signing; uploading to TestFlight. **What
  needs a Mac at hand**, with the iPhone on its cable: installing on the phone and debugging on it;
  Instruments; and the NAT64 test network (macOS Internet Sharing can make an IPv6-only NAT64
  network for testing).
- **Which Mac.** It must run the Xcode the workload binds: the installed `ios` workload (27.2.11039
  for `net11.0-ios`) wants Xcode 27.2, which needs macOS Tahoe 26.6 or later and Apple silicon
  ([Xcode versions](https://developer.apple.com/support/Xcode/),
  [Xcode 27 on Intel](https://developer.apple.com/forums/thread/829619)): a Mac mini with M1 (2020)
  or later. An Intel Mac mini (2018) stops at macOS Sequoia
  ([Tahoe's Macs](https://support.apple.com/en-mz/122867)), so an Xcode 26 and `net10.0-ios` only,
  with a .NET 10 iOS workload pinned to match that Xcode
  ([.NET for iOS releases](https://github.com/dotnet/macios/releases)); older Intel Macs can't run
  an Xcode that builds for current iOS. Apps built with Xcode 27 must use the UIScene life cycle.
- **From Visual Studio**: Pair to Mac is still the way in Visual Studio 2026: Visual Studio on
  Windows drives the build on the Mac over SSH, and it works from the command line too
  (`dotnet build -p:ServerAddress=…`) ([Pair to Mac](https://learn.microsoft.com/dotnet/maui/ios/pair-to-mac)).
  Hot Restart (deploying to a cabled iPhone from Windows with no Mac) isn't in Visual Studio 2026,
  only 2022 17.14, which is also installed here; it's Debug-only and interpreted, with no asset
  catalogs or static libraries, and may not support .NET 11 at all. It could help with UI work but
  can't measure media, so the plan doesn't rely on it ([Hot Restart](https://learn.microsoft.com/dotnet/maui/ios/hot-restart)).
- **Ways to build**:
  - **A Mac at hand**, on the LAN: paired from Visual Studio, Screen Sharing for Xcode and
    Instruments, the iPhone on its cable. A change gets from Visual Studio to the phone in a few
    minutes with a debugger attached, which matters most in phases 1 and 2. With Xcode signed in to
    a free Apple ID (a "Personal Team") it can put the app on your own iPhone before you join the
    Developer Program: such builds expire after seven days and can't have push notifications
    ([Apple forums](https://developer.apple.com/forums/thread/768748)), but phases 1 to 4 need
    neither.
  - **GitHub's macOS runners, with no Mac at all.** The `xcode-27` runners have Xcode 27.2 and
    .NET 11.0.100 ([runner images](https://github.com/actions/runner-images)), and are free for a
    public repository like this one (US$0.062 a minute for a private one). A workflow installs the
    `ios` workload, builds in Release, signs with a distribution certificate and profile kept as
    repository secrets (which pull requests from forks don't get), and uploads with
    `xcrun altool --upload-package` and an App Store Connect API key; internal testers get the
    build through TestFlight with no review. It's worth having in any case, for releases. What it
    can't do, and what does instead:
    - *Installing over the cable*: TestFlight. Or a development build installed from Windows over
      USB with an unofficial tool such as pymobiledevice3 (not tried).
    - *A debugger on the phone*: the app's own log, shown in the app or sent to the desktop, and
      TestFlight's crash reports.
    - *Instruments*: the app measures itself (section 2, CPU and battery). Coarser, but it was
      enough for phase 2 to compare the relay with native video.
    - *The NAT64 test network*: a carrier whose mobile network is IPv6-only, or a Linux box running
      NAT64 and DNS64 (Jool or Tayga, with Unbound or BIND) as a Wi-Fi network.

    It costs two things. The Developer Program from the first day: signing for a device outside
    Xcode needs a real certificate and profile (both can be made in a browser on
    developer.apple.com, the certificate request with `openssl` on Windows). And time: a test round
    is a runner build, the upload and Apple's processing, probably 15–40 minutes against a few
    minutes with a cabled Mac (an estimate, not measured). Azure Pipelines' free macOS images only
    have Xcode 26.
  - **Both, with an Intel Mac.** The runner builds with .NET 11; the Intel Mac only installs the
    signed build over the cable (`xcrun devicectl device install app`) and shows the phone's log
    (Console). Whether Xcode 26's tools can install on, and run Instruments against, an iPhone on
    iOS 27 hasn't been checked.
  - **A rented Mac**: Scaleway's Mac mini M4 at about €0.22 an hour, AWS EC2 Mac, both with a
    24-hour minimum; MacinCloud (a dedicated plan, for admin rights). A phone can't be cabled to a
    cloud Mac, so it gives nothing a runner doesn't, at a higher price, except Xcode on a screen when
    one is needed (setting up signing, looking into a build failure).
- **Signing** needs the Apple Developer Program account (US$99 a year): the team ID, an App ID
  (bundle ID) with Push Notifications, development and distribution certificates, provisioning
  profiles (Xcode on the Mac can manage them once signed in), test iPhones registered by UDID, and
  the APNs key for the push server. App Store Connect: the app record, TestFlight groups, the
  listing. All of that is yours to create; this plan names what's needed.
- **Test hardware**: an iPhone (ideally the oldest model to be supported, for the performance
  numbers), later an iPad, and a Bluetooth headset.

## 7. Phases

Rough sizes are focused working weeks for one developer with a Mac at hand, after the Apple
account is there.

| # | Phase | What it proves | Size |
|---|---|---|---|
| 0 | **Set-up** (yours, with help): a build machine (a Mac at hand, a GitHub workflow that builds, signs and uploads to TestFlight, or both; section 6), the Developer Program (with a Mac and a free Apple ID it can wait until phase 5), an iPhone registered (not needed for TestFlight), the bundle ID. **Done** on the GitHub route: a bare app and the `softphone-ios` workflow, with the account steps in [README.md](README.md); signed builds have reached the iPhone through TestFlight since 9 December 2026. | That a signed app can be put on the phone. | Days |
| 1 | **An audio call from an iPhone to the desktop softphone.** A bare UIKit app (an address field, Call, End; no page yet), SIPSorcery over dual-mode UDP straight to the desktop on the same Wi-Fi, native audio with voice processing, G.711 then G.722, a first jitter buffer, the call reported to CallKit so its audio session is the real one. Release build on the phone. | The toolchain, signing and the Release runtime on a device; SIPSorcery's SIP, RTP and SDES-SRTP on iOS; the local network prompt; echo cancellation on the speaker; audio quality and CPU over a 10-minute call, locked half of it. | 1–1.5 weeks; 1.5–2.25 on the runner route |
| 2 | **The video spike** (the decision gate). On the same app, with the call's audio native under CallKit: **2a** a cut-down test page in WKWebView (`app://localhost/`), video only, fed by `MediaRelay` with the desktop's test pattern (720p30 H.264) and sending the phone's camera. Does the page's camera and decoding keep going while CallKit holds the audio session, through locking and unlocking and a cellular call? Does the loopback ICE link form on Wi-Fi, on cellular alone, and with the local network permission refused? **2b** native video: `AVSampleBufferDisplayLayer` for theirs, `AVCaptureSession` and VideoToolbox for ours, and Picture in Picture. Both measured the same way (frame rate, glass-to-glass delay from the pattern's clock, lip sync against the native audio, CPU, battery over 30 minutes, thermal state) on the oldest iPhone to be supported, next to FaceTime. **Decided 10 December 2026: native**, since the page can't link to the app on cellular alone ([Video: native](#video-native)); native's behaviour away from the screen and its battery are still being measured. | Where video lives, with numbers: the relay or native. | 2–3 weeks; 3–4.5 on the runner route |
| 3 | **The real UI.** The shared page in WKWebView, a `chrome.webview` shim, the host split into a shared project (desktop and iOS both use it, `MainForm`'s message switch moved into it), the page's audio features answered by C# (mute, privacy mode, levels, music on hold, tones, the route picker), passwords in the Keychain, data in Application Support, the phone layout's iOS details (safe areas, no F12, things that don't apply on a phone hidden). Calls out, in the foreground, with the full UI; native video views placed under the page, where it says its stage, tiles and self view are (phase 2). **On the phone as 27.1, 11 December 2026**: a video call to the desktop worked (1280×720 at 30 fps both ways; DTMF, mute, the camera and privacy mode all reached the app). Fixed after it: the self view toggle now shows and hides the native corner preview, and Go live is gone from the More menu. 28.1: after a lock, iOS left Picture in Picture up over the app until the call ended (the call's own view black), so the app now closes it whenever it's back on screen. The green call pill opening CallKit's screen rather than the app is iOS's choice: apps have no say in where it goes. Built: the host split into `../shared` (the desktop checked, two copies calling with video, DTMF and text) with a media seam (`ICallMedia`: `MediaRelay` on the desktop, `NativeCallMedia` here); the page in WKWebView at `app://softphone/`; `CallCenter` taking each call to CallKit (incoming ones too, while the app is open); mute and privacy mode as CallKit mute; the level bars from the app; the page's own hold tune made natively (in place of the library's music file, so callers hear the same from both); the routes as an action sheet of the session's own (the earpiece, the speaker, each headset) rather than `AVRoutePickerView`, which can't be opened from code without tapping its private button; no local keypad tones, as the desktop has none; Your devices, Go live, network input and simulated loss hidden. The page's native paths were checked in a browser with a stand-in for the shim. | The page works as the iOS UI over native video; the desktop keeps working on the shared host. | 4–6 weeks |
| 4 | **CallKit and audio routing.** Every call through CallKit (out and in, while the app is open); mute, hold and DTMF from CallKit's screen kept in step with the page; speaker, earpiece, Bluetooth, AirPods; a cellular call interrupting ours. **On the phone as 29.1, 11 December 2026**: the Picture in Picture fix worked (closed each time the app came back), and CallKit's hold and resume held and resumed the call. Fixed after it: on a video call, iPhone on the ▾ did nothing, because video chat mode's own route is the speaker, so choosing the earpiece now moves the session to voice chat mode first. Built: calls out and in reported to CallKit already (phase 3), now two at a time as on the phone (one active, one held; a third goes ahead without CallKit); hold both ways (the page's hold and switching calls reported with `CXSetHeldCallAction`, CallKit's screen and the system's hold for a cellular call applied as the page's hold, so the held call gets music, silence or SIP hold as its account says; CallKit takes the audio session away while every call's held and gives it back on a resume, with the app's own activation as the fallback); CallKit's keypad sent as the page's is; the ▾ by Mute shows the route (a handset, the speaker or headphones, with its name) and follows it as headsets come and go; the engine started again after an interruption (Siri, an alarm); the app's glyph on CallKit's button back to the app. Mute was done in phase 3, the route list too. | Calls behave like phone calls: lock the phone mid-call, take a cellular call, switch to AirPods. | 1–2 weeks |
| 5 | **Incoming calls by push.** The phone: PushKit, report from the push, register on waking, answer before the INVITE arrives, the caller giving up first. sipsorcery-servers2: push parameters on bindings, the application server's wait, the APNs sender. **The phone's half written 11 December 2026**, on top of phase 4, not yet on the phone: PushKit's token on each registration's Contact as RFC 8599's `pn-provider`, `pn-param` (the team ID from the Keychain's access group) and `pn-prid` (kept between launches, so the first registrations carry it), asking for a week's registration; every push reported to CallKit before its handler returns, with the CallKit ID made from the push's Call-ID ([The push](#the-push)); SIP opened and every account registered again on a push, under a background task, and closed again when the wait's over; the INVITE taking over the push's CallKit call (by Call-ID, or else the next INVITE); answering before the INVITE (taken at once, the INVITE answered when it comes), declining before it (486 when it comes), and no INVITE (ended 10 s after registering, 30 s at most); a launch for a push (no scene, so the app knows it's in the background); before the first unlock, the call reported and ended; the Push Notifications entitlement only when the provisioning profile has it, so builds go on working until it does; the server's Feature-Caps logged; `push-test/send-voip-push.cs` to send a push with the team's APNs key, for trying it before the server's half exists. The server's half is written in sipsorcery-servers2 (registrar, application server, proxy and an APNs sender, tested against a stand-in APNs), not yet committed or deployed; the Apple steps (Push Notifications on the App ID, a new profile, an APNs key) are in [README.md](README.md#incoming-calls-by-push). | A locked iPhone rings for a call from the desktop through sipsorcery.com, and answers with audio. | 2–3 weeks (about half server) |
| 6 | **Networks and hardening.** IPv6-only (the Mac's NAT64 network, or an IPv6-only carrier or Linux NAT64 box), the DNS seam, Wi-Fi to cellular mid-call, coming back from suspension (SIP's sockets already close before the app's suspended and open again on the way back, since 27.1: iOS took them back after 12 minutes locked and SIPSorcery's TCP accept loop spun on the dead listener, millions of exceptions a second, until the UDP receive ran out of memory), STUN and TURN or a media relay for cellular (and Opus offered first, its packets longer on a poor link, for a weak uplink through the relay: 13 December 2026, section 2, [Opus](#opus)), the log shared from the app, crash reports. TestFlight to internal testers. **IPv6-only written 14 December 2026** ([section 4](#4-library-readiness-for-ios), IPv6-only networks): the library's sockets reach IPv4 through the NAT64 by a translator the app sets, SIP listens dual mode, SIP's DNS servers reachable from such a network; not yet tried on one. | It works away from home Wi-Fi; App Review's network test passes. | 2–3 weeks |
| 7 | **The App Store.** Listing, screenshots, privacy answers, the reviewers' notes and demo account; then iPad. **The app's part done 14 December 2026** ([APPSTORE.md](APPSTORE.md)): the privacy manifest, version 1.0.0, the privacy policy covering the iPhone, and drafts of the listing, the privacy answers and the notes; IPv6-only networks the same day (phase 6). App Store Connect's steps, the demo account and the screenshots are yours. | Approved. | ~1 week plus review |

About 15–20 weeks of work to a TestFlight build that rings when locked, with native video's couple
of weeks in phase 3. Phases 1 and 2 can start as soon as there's a build machine and an iPhone:
nothing in them depends on the UI. On GitHub's runners alone, the route chosen, they take about
half as long again (the second figures in the table), since every test round goes through
TestFlight (15–40 minutes from a push to the phone) and nothing can be debugged on the phone; the
later phases suffer less. The server half of phase 5 can be done any time, on Windows,
against the APNs sandbox.

### What the iPad adds

- **The desktop layouts.** At iPad widths the page lays itself out as on the desktop: the Active
  calls panel, the grid, the dock for keypad and text, the Diagnostics panel. Split View, Slide
  Over and Stage Manager resize the window, which the page already handles down to 360 px.
- **A keyboard and pointer.** The page's shortcuts (M, H, G, T, V, the number keys, Esc) work with a
  hardware keyboard, since WKWebView passes key events to the page (to be checked against iPadOS's
  own shortcuts), and hover states with a trackpad.
- **The camera while multitasking** (Split View, Slide Over, Stage Manager): allowed for an app built
  with the iOS 18 SDK and the `voip` background mode, as for PiP on the iPhone; native video turns
  it on itself (`isMultitaskingCameraAccessEnabled`). "Requires full screen" must
  be off for Split View.
- **CallKit and PushKit** are both on iPadOS. Apple's documents don't exclude Wi-Fi-only iPads and
  nothing suggests they're different, but nothing says so outright either. No cellular calls to
  share the audio with, and no earpiece: calls start on the speaker.
- Landscape, and larger self view and grid defaults. About a week once the iPhone app is done.

## 8. Risks and open questions

**Risks**, most serious first:

1. **Native audio is new code.** A jitter buffer with loss concealment and clock drift handling,
   resampling, music on hold, and the page's audio features answered from C#. The browser's WebRTC
   did all of it on the desktop; ours will sound worse than it at first. Phase 1 starts it.
2. **Native video under the page.** Phase 2 chose native video, since the page can't link to the
   app on cellular alone. Its views have to follow the page's layout (stage, tiles, self view)
   from under a transparent web view, which phase 3 builds; nothing has shown yet how well a
   WKWebView sits over them.
3. **No Mac at hand.** The GitHub runner builds, signs and uploads (the route chosen; section 6),
   but each test round goes through TestFlight, with no debugger or Instruments, which slows the
   media work of phases 1 and 2 most. An Intel Mac stops at Xcode 26 and .NET 10.
4. **Push needs the server.** Incoming calls when the app is closed need sipsorcery-servers2 work
   and the APNs key on the server. Accounts at other providers only ring a closed app through
   sipsorcery.com's registration agent.
5. **Mobile networks.** Carrier NAT with no TURN or media relay, IPv6-only networks with the
   library's own DNS, and network changes mid-call. These won't show on home Wi-Fi.
6. **A new runtime, and speed.** CoreCLR on iOS is a month old (.NET 11); Mono on `net10.0-ios` is
   the fallback until its support ends in May 2027, and NativeAOT builds too. Phase 1's audio
   runs no interpreted code and costs the same on NativeAOT (section 2, CPU and battery). On the
   phone, work in 20 ms bursts runs at a low clock and each UDP send costs about 0.4 ms of kernel
   time, so video's packet rates will cost more than its codec work alone suggests.
7. **Lip sync** if audio is native and video stays in the page.
8. **Yearly churn.** Apple requires a new Xcode and SDK for uploads every spring, which brings a
   .NET for iOS update with it, and WebKit's WebRTC changes with each iOS release.
9. **App Review.** A calling app needs something to call (iptel.org's public test addresses, with
   no account, and a demo account to register, optional); an HTML UI is fine as long as the app
   is clearly more than a website (CallKit, push, native audio).

**Open questions** for the spikes: does the page's video keep going while CallKit holds the audio
session; does the loopback link form on cellular alone and without local network permission; is
720p30 smooth and cool on an older iPhone, relayed or native; how much do managed SRTP, Opus and the
DTLS handshake cost (Opus measured on a PC, section 2, [Opus](#opus); the phone's bench has it). (What the interpreter ends up running, asked here before phase 1: none of
the audio path, section 2.)

**Decisions that are yours:**

- ~~How to build~~ Decided on 9 December 2026: GitHub's runners alone for now, because your Mac
  mini has no screen. A Mac at hand can join later (section 6).
- The Apple Developer account: as an individual or as SIP Sorcery PTY LTD (an organisation account
  needs a D-U-N-S number, and its name is the seller shown on the store).
- The app's name and bundle ID, and the lowest iOS version to support (`net11.0-ios` allows 15;
  17 or 18 is reasonable, and it decides the oldest iPhone that has to perform).
- Which accounts the first release supports: sipsorcery.com only (push works), or any provider
  (calls when closed only through the registration agent).
- Running the push sender on sipsorcery.com, and holding the APNs key there.
- Whether to build a TURN server or media relay for calls over mobile data.
- Audio-only first release, or video from the start.
- Guest accounts created in the app (needs in-app account deletion and a captcha in the app), or
  sign-in only.
- Price (free?), the markets (China excluded if CallKit; France reopens export compliance), iPad
  in the first release or after.
