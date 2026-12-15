# Softphone v2 – iOS

The softphone for the iPhone, at phase 5 of [PLAN.md](PLAN.md) (the phone's half of incoming
calls by push): the desktop's page, in a WKWebView, over the desktop's host code (`../shared`),
with each call's audio and video native under CallKit. Built, signed and put on TestFlight by a
GitHub workflow, with no Mac.

The page is the desktop's `wwwroot`, bundled and served at `app://softphone/`. It talks to the app
through the `chrome.webview` it has in WebView2, which a script put in before the page's own
provides (`PageViewController.cs`). The host is the desktop's too (`PageHost`, `Phone`, accounts,
contacts and history), so the page works as it does there: accounts and registering, calls in
and out, hold, transfer, the keypad, real-time text, history. What's different is the media:
there's no `MediaRelay` and no RTCPeerConnection in the page. Each call's audio goes through
`AVAudioEngine` with Apple's voice processing, its video through VideoToolbox and the camera, and
both under CallKit, so a call shows like a phone call (the status bar, the Dynamic Island, the
lock screen's call screen) and keeps going with the phone locked.

The page still draws everything; the app answers its audio features: mute and privacy mode (as
CallKit mute, so the call screen agrees), the level bars (worked out as the page's analyser would),
music on hold and silence for the calls without the microphone, and the ▾ by Mute, which lists the
phone's audio routes. A video call's picture is a native view under the page, where the page says
its stage or tile is, with the page clear above it.

With no debugger on the phone, the log is how to see what happened: SIP messages, the network, RTP
counts, the jitter buffer, CallKit, the audio session, route and engine, the levels each way every
5 s, the page's own log and errors, the app coming and going, and anything that went wrong.
*Settings › Diagnostics › Share the app's log* sends the log file (every launch, up to 4 MB) with
the share sheet: AirDrop or Mail it to the PC. The readings are the app's own CPU time
(`getrusage`), the thermal state, the battery and memory, every second; at the end of a call the
log sums them up, split by whether the app was on screen, in the background or the phone locked.

| File | What it is |
|---|---|
| [`PLAN.md`](PLAN.md) | The plan: architecture, media, push, phases, risks. |
| `SIPSorcery.Softphone.iOS.csproj` | The app: `net11.0-ios`, plain UIKit, referencing SIPSorcery. |
| `Info.plist` | iPhone only, portrait, the scene life cycle Xcode 27 requires; the microphone, camera and local network prompts' text; the `audio` and `voip` background modes (CallKit refuses calls without `voip`). The bundle ID and versions come from the `.csproj` and the workflow. |
| `Resources/PrivacyInfo.xcprivacy` | The privacy manifest: no tracking, and the reasons for the APIs Apple asks about. |
| `Main.cs`, `AppDelegate.cs`, `SceneDelegate.cs` | The app's start and its one window; the log, the readings and the host started (data in Application Support, passwords through the Keychain), and the app's comings and goings noted. |
| `PageViewController.cs` | The screen: the page in a WKWebView, served from the bundle at `app://softphone/`, with the `chrome.webview` shim, the page's errors into the log, and a reload if iOS ends the web view's process. Puts the call's video under the page where the page says (`native-layout`), paints the page's colour behind it, and shows the audio route menu and the share sheet. |
| `IosHost.cs` | The shared host (`../shared/PageHost.cs`) on the phone: messages to the page through the web view, the log into `AppLog`, the microphone and camera asked for before a call, answering and ending through CallKit, what only the phone answers (the level bars, mute, the camera and the self view, the route menu, Share log, Bench, copy), and SIP closed before the app's suspended and opened again on the way back (iOS takes back a suspended app's sockets). |
| `CallCenter.cs` | The shared `Phone`'s calls as iOS sees them: each reported to CallKit (out and in), the audio session, the microphone and speaker given to the connected call that isn't on hold, its video started, mute per call through CallKit, and music on hold or silence for the rest. |
| `VoipPush.cs` | PushKit's VoIP pushes: the token onto each registration's Contact (RFC 8599's `pn-` parameters, through `Phone.SetPush`), kept for the next launch; each push handed to `CallCenterPush.cs`. |
| `CallCenterPush.cs` | Calls announced by a push, before their INVITE: rung through CallKit at once, SIP woken, and the INVITE taking over the push's CallKit call (by Call-ID); answered or declined before the INVITE, and given up on when it doesn't come. |
| `push-test/send-voip-push.cs` | Sends the phone a VoIP push as the server will, with the team's APNs key (`dotnet run`; not part of the app). [Incoming calls by push](#incoming-calls-by-push) says how. |
| `NativeMedia.cs` | The calls' media seam (`../shared/CallMedia.cs`) done natively: the RTP session (Opus, G.722, PCMU, PCMA; H.264 for video; SRTP with SDES keys when the far end takes them), DTMF, and the far end's RTCP reports as call quality, their loss and round trip passed to Opus. |
| `CallAudio.cs` | One call's audio over its RTP session: the codec, packets out (20 ms, or 40 or 60 for Opus on a poor link), decoding into the jitter buffer, mute, and taps for the level bars. |
| `OpusAudio.cs` | Opus for a call ([Opus](#opus)): Concentus, SIPSorcery's managed libopus, at 16 kHz; what it offers, the far end's fmtp honoured, in-band FEC, a lost packet made from the next one's FEC or Opus's own concealment, and `OpusSendAdapter`, which lengthens the packets and lowers the bitrate when the far end's reports show loss or a growing round trip. |
| `Levels.cs` | The level bars' numbers, as the page's WebAudio analyser would have them (FFT 512, the same smoothing, range and 28 bands). |
| `QuietAudio.cs` | Music on hold (the page's own tune, made the same way) or silence, 20 ms at a time, for the calls without the microphone. |
| `AudioRoutes.cs` | The ▾ by Mute: the earpiece, the speaker, and each headset, Bluetooth or wired; and where the audio goes now, which the ▾ shows (a handset, a speaker or headphones) as AirPods come and go. |
| `KeychainProtector.cs` | Passwords as the desktop keeps them with DPAPI: AES with an HMAC, under a key kept in the Keychain on this phone only. |
| `AppInfo.cs` | The app's version and build (Info.plist's) and the library's. |
| `LocalNetwork.cs` | Whether iOS lets the app reach the local network: one byte to the Wi-Fi subnet's first address, at launch (so iOS asks then, not in a call) and at each call. |
| `CallKitProvider.cs` | CallKit's provider and call controller: start, answer, end, mute, hold, the keypad, incoming calls, and the audio session's activation. Two calls, one active and one held (ours or a cellular one); the app's glyph on the call screen's button back to the app (`CallKitIcon.png`). |
| `AudioIO.cs` | The microphone and speaker: `AVAudioEngine` with voice processing; a sink node copies the microphone into a ring on the I/O thread (a tap if the sink gives nothing), a send thread resamples it to the codec and sends; a source node at 16 kHz plays the jitter buffer. After the engine's configuration changes it waits for the burst to end, then carries on, starts the same engine again, or (failing that) builds a new one, and does the same once an interruption (Siri, an alarm) is over. Logs the levels and the I/O's regularity every 5 s. |
| `ClockSender.cs` | When the microphone gives nothing for 250 ms (none allowed, the engine restarting or given up), the send thread sends silence or the test tone by the clock, so the far end always gets audio. |
| `PlayPath.cs` | The speaker side's reading of the jitter buffer: 10 ms at a time, resampled to 16 kHz, in whatever sizes the I/O asks for. |
| `VideoCall.cs` | A call's video and what's measured of it, to the log every 5 s and for the whole call at its end. Phase 2 chose native video over a page in a WKWebView fed by the desktop's relay (PLAN.md section 2); the page path is in the history of PR 2001. |
| `FrameTimes.cs`, `DesktopClock.cs` | Their frames arriving and being shown, matched by RTP timestamp, against the audio's time from arriving to being heard, for lip sync; and the desktop's clock from its RTCP sender reports, shown beside their video (**Desktop clock**), so a screenshot beside the test pattern's clock gives the glass-to-glass delay. |
| `NativeReceive.cs`, `NativeSend.cs`, `NativeVideo.cs` | Their H.264 decoded by VideoToolbox and shown on an `AVSampleBufferDisplayLayer` as soon as it's decoded; our front camera from `AVCaptureSession` through VideoToolbox's encoder (Constrained Baseline, low-latency rate control); Picture in Picture for the video call on leaving the app. |
| `SystemCpu.cs` | The whole phone's CPU (`host_processor_info`), since Apple's media services capture, encode and decode in other processes. |
| `JitterBuffer.cs` | The first jitter buffer: reordering, loss concealment, and a delay that follows the network and the drift between the two clocks. When the speaker side stops for a while (a route change), it drops what piled up at once. What Opus makes up for a lost packet goes where that packet would have, if it hasn't been played yet. |
| `Resampler.cs` | A polyphase windowed-sinc resampler between the hardware's rate and the codec's. |
| `RtpStats.cs` | Packets, loss and jitter (RFC 3550) of what arrives, for the log. |
| `ToneAudio.cs` | A stand-in for the microphone and speaker: sends a beep each second and reads the jitter buffer on a clock. Used when the audio engine won't start or there's no microphone. |
| `AppLog.cs`, `Readings.cs` | The log, and the readings: CPU (`getrusage`), the thermal state, battery and memory each second, and a summary at the end of each call split by on screen, in the background and locked. |
| `ThreadCpu.cs` | Each thread's CPU from Mach (`task_threads`, `thread_info`), added up by the thread's name, so the readings show where a call's CPU goes: every 10 s in the log file, and for the whole call at its end, with the kernel's part. Apple's audio I/O thread is shown with the time spent in our callbacks inside it. |
| `Steps.cs` | The time each step of the audio takes, as it runs in a call: resampling, encoding, sending (SRTP inside it), decoding, the jitter buffer, the speaker's reads. Logged every 10 s beside each thread's CPU, and for the whole call at its end. |
| `RuntimeCheck.cs` | What the runtime runs our code with: the methods CoreCLR interprets (from its own events), the ReadyToRun methods it uses, and each thread's quality of service. Logged every 10 s and after the bench. |
| `Bench.cs` | *Settings › Diagnostics › Time the audio work*: each step of a call timed on its own, in milliseconds per second of audio, hot and in bursts as a call does it, at three qualities of service (the performance cores, the call's own, the efficiency cores), with UDP sends over the loopback and to the LAN, and Opus's encode at four complexities, its decode, FEC and concealment. The same file runs on a PC for comparison. |
| `../shared/` | The host shared with the desktop (a project reference): the page's messages, SIP and the calls, accounts, contacts, history, and the library's warnings into the log. |
| `../desktop/wwwroot/` | The page, bundled as it is (`BundleResource`); its iOS look is in `styles.css` under `data-host="ios"`. |
| `Assets.xcassets/` | The app icon, 1024 px. Made by `make-icon.py`. |
| `make-icon.py` | Draws `../desktop/softphone.svg` with headless Edge (as `../store/make-assets.py` does) and cuts the iOS icon from it, and `CallKitIcon.png`, the glyph alone for CallKit's call screen. Run it again if the icon changes. |
| [`../../../.github/workflows/softphone-ios.yml`](../../../.github/workflows/softphone-ios.yml) | The workflow that builds, signs and uploads it. |

## Calling the desktop

The desktop softphone takes direct calls with no account, on its SIP port (5060, or another if
something else has it, such as MicroSIP). Its home screen shows the address: *Direct calls reach
you at sip:192.168.1.20:5060*. Windows asks to let it through the firewall on its first run; it
needs that for private networks.

1. The first time the app opens, iOS asks to find devices on the local network: **Allow**.
   (Refused, the call can't reach the PC: *Settings › Privacy & Security › Local Network ›
   Softphone* turns it on. The log says which it is at launch and at each call.)
2. On the phone, type that address (or just `192.168.1.20:5060`) in the bar and tap **Call** or
   **Video call**. The first time, iOS asks for the microphone (and the camera, for video):
   **Allow** (refused, the far end hears the test tone, or sees nothing of yours).
3. Answer on the desktop.

A desktop softphone registered with a SIP server can be called there instead, such as
`alice@sipsorcery.com`: the signalling goes through the server and the audio straight between
the two on the Wi-Fi.

The phone offers Opus, then G.722, PCMU and PCMA; the desktop sends the first of those it has,
Opus ([Opus](#opus)), and a phone without Opus gets G.722. Calls
the other way ring on the phone as a phone call does while the app is open (PushKit, for when
it isn't, is phase 5). Accounts are added in the page as on the desktop.

## Calls over mobile data

On cellular the phone is behind the carrier's NAT (its `pdp_ip0` address is a private one), so
plain RTP, the first try for a contact with Media on Automatic, has no way through. A WebRTC call
does: it has ICE, and the phone's Settings › Network has STUN on by default (Cloudflare's
server), so the phone offers the address the internet sees as well as its own. Both apps can add
a relay for when there's no direct way, and on mobile data the phone may need its own: a relay
talks UDP to the far end, and from some mobile networks UDP to Cloudflare's relays gets through
for some calls and not others, where the phone's own relay can be reached over TCP.

1. On the desktop, and on the phone: Settings › Network › *Relay calls through Cloudflare TURN*,
   with the TURN key's ID and API token from Cloudflare's dashboard (Realtime › TURN Server). The
   status says *Relay ready* once it has passwords. *Always relay* makes every WebRTC call go
   through it, to try it at home first. On the phone the token is kept like the account
   passwords, with a key in the Keychain.
2. On whichever end places the call, the contact's **Media** set to **WebRTC** (Contacts, the
   contact's edit). Calls the other way are answered in kind.
3. Turn the phone's Wi-Fi off, and call.

The phone's log (Share log) has the call's ICE lines: what it offered (`gathered our candidates:
1 srflx, 2 host`) and the pair it connected on; with the desktop relaying, the desktop's end of
that pair is `relay`, and with the phone relaying too its end is `relay` as well (`gathered our
candidates: 1 relay (TURN over TCP), …` says how it reached Cloudflare). See the desktop's
[DESIGN.md](../desktop/DESIGN.md#stun-and-the-relay).

A mobile uplink can carry far less than Wi-Fi, so the phone's video follows what the far end's
reports say gets through: it starts at 300 kbit/s, goes up to 1.5 Mbit/s when there's room, and
on a weak signal goes down to a smaller picture at 15 frames a second, or pauses, so the sound
gets through ([PLAN.md](PLAN.md#video-native)). The log's `native video:` lines say what it's
aiming at and why it changed.

Through a relay reached over TCP nothing is lost, it's late: a stall on the mobile network holds
everything back and then delivers it at once. The jitter buffer drops such a backlog rather than
playing the call that far behind (*a backlog after a stall* in its `jitter buffer:` log lines),
much as UDP would have lost those packets.

As with any phone call under CallKit, the side button hangs up rather than locking the phone,
unless *Settings › Accessibility › Touch › Prevent Lock to End Call* is on. Locked, the call
carries on, and the lock screen's call screen has mute, the speaker and End.

## IPv6-only networks (NAT64)

App Review tests apps on an IPv6-only network with DNS64 and NAT64 (guideline 2.5.5), and some
mobile networks are like it. There the phone has no IPv4 address, and an IPv4 address (sipsorcery.com,
which has no IPv6, a far end's media, a STUN or TURN server) is reached through the network's NAT64
gateway, at an IPv6 address the network makes up for it. The app asks iOS for that address
(`getaddrinfo`, as Apple asks apps to) and SIPSorcery's sockets send to it; SIP listens on IPv6 as
well as IPv4; and SIP's DNS asks public resolvers through the gateway (`Nat64.cs`,
[PLAN.md](PLAN.md#4-library-readiness-for-ios)). On any other network none of this changes anything.

The share log says what it found:

- `network: satisfied, wifi, IPv4 no, IPv6 yes, DNS yes (IPv6 only: IPv4 through NAT64)` at launch,
  and `network: changed to …` on each change of network.
- `nat64: this network reaches IPv4 through a NAT64 gateway, prefix 64:ff9b::/96` once, on such a
  network.
- `sip dns: at launch, asking 64:ff9b::808:808, …`: SIP's DNS servers, here through the gateway.

**Testing it.** Not yet tried on such a network (14 December 2026). Any of these makes one:

- *A Mac*, anyone's, for an hour: System Settings › General › Sharing, Option-click *Internet
  Sharing* for *Create NAT64 Network*, sharing the Mac's wired or other connection over Wi-Fi
  ([Apple](https://developer.apple.com/support/ipv6/)). The phone joins that Wi-Fi.
- *A Linux box or an OpenWrt router* with a Wi-Fi network of its own that gives IPv6 only (router
  advertisements, no DHCPv4): NAT64 by Jool (`jool` and `kmod-jool-netfilter` on OpenWrt) or Tayga
  on `64:ff9b::/96`, and DNS64 in Unbound (`module-config: "dns64 validator iterator"`,
  `dns64-prefix: 64:ff9b::/96`). If the box has no IPv6 to the internet, add
  `dns64-synthall: yes`, so names with IPv6 addresses (Cloudflare's) go through the gateway too.
- *A mobile network that's IPv6-only* with NAT64. Many run a CLAT on the phone as well
  (464XLAT), which hides the problem, so a result there proves less.

Then, on that network: the phone registers (the account shows as registered, with the
`nat64:` line in the log), a call to the desktop with Media on WebRTC connects both ways, with
and without *Always relay*, and so does a call from the desktop. A call to the phone by push
too, with the app closed.

From an IPv6-only network, plain RTP (Media on Automatic, first try) to a far end with IPv4
only works just when the far end sends its audio to where the phone's comes from: the phone's
SDP has its IPv6 address, which the far end can't reach. The desktop softphone doesn't
(SIPSorcery follows the media's source only when the SDP's address is a private one), so a call
to it needs WebRTC, with the relay on, as on mobile data. **For App Review** the reviewer calls
`music@iptel.org` and `echo@iptel.org`, which do follow it, so plain RTP gets through.
sipsorcery.com having an IPv6 address (an AAAA record, and its servers
listening on IPv6) would take the gateway out of SIP's path, a change on the servers for you to
decide.

## Opus

Calls use Opus when the far end has it, as the desktop's page does, and G.722 when it doesn't. It's
Concentus, SIPSorcery's managed libopus, at 16 kHz (wideband, the rate the phone's audio runs at),
48 kHz in RTP as RFC 7587 has it. PLAN.md section 2 says why not AudioToolbox's Opus.

- **The offer**, first: `a=fmtp:111 minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000`.
  `maxplaybackrate` asks the far end to send no more than wideband. (When the desktop offers, the
  phone's answer carries the desktop's fmtp back, as SIPSorcery's answers do, so the page doesn't
  see it; the phone decodes whatever comes to 16 kHz.)
- **What it sends**: 24 kbit/s, 20 ms packets, complexity 5, with in-band FEC: each packet carries
  a rougher copy of the one before, set for 5% loss. The far end's fmtp is followed: FEC only if it
  asks (`useinbandfec=1`), and its `maxaveragebitrate`, `maxplaybackrate` and `cbr`.
- **On a poor link** the far end's RTCP reports change it. A report with 3% loss or more, or a
  round trip over 500 ms or double its shortest (and 150 ms more), makes the packets longer: 40 ms,
  then 60 ms, at least 2 s apart, at 20 kbit/s (the lowest at which Concentus still sends FEC).
  FEC is set for the loss they report, 5–25%. After a minute with nothing wrong it steps back.
  Longer packets mean fewer headers, which on a relay over TCP (about 120 bytes a packet) is most
  of the cost: what the phone sends falls from about 112 kbit/s for G.722 to about 72 for Opus at
  20 ms, 44 at 40 ms and 36 at 60 ms.
- **What arrives**: a lost packet is made from the next packet's FEC if that comes in time, and by
  Opus's own concealment if not (up to 60 ms of it); the jitter buffer puts it where the lost one
  would have gone, if that hasn't been played yet.

The log has it. At the start of a call, `audio: OPUS/48000 (payload type 111), … opus 24 kbit/s,
20 ms packets, FEC for 5% loss, complexity 5; theirs asks for "…"`; on each change,
`opus: their report: 8.6% lost, round trip 20 ms (shortest 20): loss, so longer packets: now 20
kbit/s, 40 ms packets, …`; and every 5 s, `opus: sending …; opus received: 1303 decoded, FEC for 129
lost (2580 ms), concealed 140 ms`. The desktop started with `--loss-audio 10` drops a tenth of the
audio it sends, which shows the phone's FEC at work.

## Building

- **On Windows**, `dotnet build -c Release -r ios-arm64` in this folder compiles the C#, which
  catches most mistakes, but makes no app: that needs Xcode.
- **On GitHub**, the `softphone-ios` workflow runs on every push to a branch that changes this
  folder, except master (a merge there would upload over the branch being tried), and from
  the Actions tab: *Run workflow*, for any branch. It runs on GitHub's `xcode-27` macOS
  runner, free for this public repository. With the secrets below it builds in Release for the
  phone, signs for the App Store and uploads to TestFlight. Without them it builds for the
  simulator, which still checks that the app and SIPSorcery compile and link for iOS.
- **For a release**, a `softphone-v<version>` tag runs it too, for the build to submit for App
  Review ([../README.md](../README.md#releasing)). The tag has to be the app's version, and the
  secrets have to be there, or it stops at the start. Other tags don't run it.

The build number is the run number and attempt (`42.1`), since App Store Connect takes each number
once. The version, the one the App Store shows, is the softphone's, `SoftphoneVersion` in
[`../Version.props`](../Version.props), which the Windows app shares.

A push builds on CoreCLR (ReadyToRun and the interpreter); *Run workflow* can pick NativeAOT
instead, uploaded as `42.1.1` (locally, `-p:SoftphoneRuntime=nativeaot`). The screen shows which
it is after the version. A call costs the same on both.

## Measuring the CPU

To see where a call's CPU goes: open the app, tap *Settings › Diagnostics › Time the audio work*
(about 30 s; not during a call), then make a call to the desktop for a minute or so, end it and
tap *Share the app's log*. The log has the
bench's lines (`bench:`), each step's time in the call (`readings: steps`, and `readings for the
call by step` at the end), each thread's CPU with the kernel's part, and the methods the runtime
interpreted (`runtime:`). PLAN.md section 2, *CPU and battery*, has what they showed. Compare the
bench's paced lines with the call, not its hot ones: the phone runs a call's 20 ms bursts at a low
clock.

## Setting up TestFlight

Each step needs your Apple account or the repository's settings, so they're yours. All of them can
be done on Windows, in a browser and PowerShell. Git for Windows has the OpenSSL they use:

```powershell
$openssl = "C:\Program Files\Git\mingw64\bin\openssl.exe"
```

1. **Join the Apple Developer Program** (US$99 a year) at
   [developer.apple.com/programs/enroll](https://developer.apple.com/programs/enroll/), as an
   individual or as the company (which needs a D-U-N-S number; the name becomes the seller on the
   App Store). Approval can take a day or two.

2. **Register the App ID.** In [Certificates, Identifiers & Profiles](https://developer.apple.com/account/resources/identifiers/list),
   *Identifiers*, **+**, *App IDs*, *App*. Give it a description and an explicit bundle ID, such as
   `com.sipsorcery.softphone`: it's yours to choose, and it can't change once the app is in App
   Store Connect. Tick **Push Notifications** now; phase 5 needs it, and adding it later means a new
   profile.

3. **Make the distribution certificate.** Make a private key and a certificate request (put your
   own email and name in; Apple doesn't check them):

   ```powershell
   & $openssl req -new -newkey rsa:2048 -nodes -keyout distribution.key -out distribution.csr -subj "/emailAddress=you@example.com/CN=Your Name/C=IE"
   ```

   then *Certificates*, **+**, **Apple Distribution**, upload `distribution.csr`, and download
   `distribution.cer`. Put the certificate and key together in a `.p12` with a password of your
   choosing (the older encryption options are the ones macOS's keychain reads):

   ```powershell
   & $openssl x509 -inform DER -in distribution.cer -out distribution.pem
   ```

   ```powershell
   & $openssl pkcs12 -export -inkey distribution.key -in distribution.pem -out distribution.p12 -name "Apple Distribution" -keypbe PBE-SHA1-3DES -certpbe PBE-SHA1-3DES -macalg sha1
   ```

   `distribution.key` and `distribution.p12` are the signing identity: keep them somewhere safe
   and out of the repository.

4. **Make the provisioning profile.** *Profiles*, **+**, *Distribution*, **App Store Connect**, the
   App ID, the certificate, a name (say *Softphone App Store*), and download the
   `.mobileprovision`. The workflow builds the app with this profile's bundle ID, so the one in
   the `.csproj` doesn't matter.

5. **Add the app to App Store Connect.** In [App Store Connect](https://appstoreconnect.apple.com/apps),
   **+**, *New App*: iOS, the app's name (it must be unique on the App Store, and it can be changed
   until the app is first released), a language, the bundle ID, and an SKU (any string, say
   `softphone-ios`). Then *App Information*: its **Apple ID** is a number the upload needs.

6. **Make an App Store Connect API key** for the workflow to upload with. *Users and Access*,
   *Integrations*, *App Store Connect API*, *Team Keys* (the first time, request access), **+**: a
   name (say *GitHub softphone-ios*) and the **Developer** role, which is enough to upload
   ([roles](https://developer.apple.com/help/app-store-connect/manage-builds/upload-builds)).
   Download the `AuthKey_<key ID>.p8` (it can be downloaded only once), and note the **Key ID** and
   the **Issuer ID** shown above the list.

7. **Give the workflow the secrets.** In the repository's *Settings*, *Secrets and variables*,
   *Actions*, or with the GitHub CLI in the folder holding the files (each `gh` command asks for or
   reads the value; nothing is typed into the command line except where shown):

   ```powershell
   [Convert]::ToBase64String([IO.File]::ReadAllBytes("$PWD\distribution.p12")) | gh secret set IOS_DISTRIBUTION_P12_BASE64 --repo sipsorcery-org/sipsorcery
   ```

   ```powershell
   gh secret set IOS_DISTRIBUTION_P12_PASSWORD --repo sipsorcery-org/sipsorcery
   ```

   ```powershell
   [Convert]::ToBase64String([IO.File]::ReadAllBytes("$PWD\Softphone_App_Store.mobileprovision")) | gh secret set IOS_PROVISIONING_PROFILE_BASE64 --repo sipsorcery-org/sipsorcery
   ```

   ```powershell
   Get-Content -Raw "AuthKey_<key ID>.p8" | gh secret set APPSTORE_CONNECT_API_KEY_P8 --repo sipsorcery-org/sipsorcery
   ```

   ```powershell
   gh secret set APPSTORE_CONNECT_API_KEY_ID --repo sipsorcery-org/sipsorcery
   ```

   ```powershell
   gh secret set APPSTORE_CONNECT_API_ISSUER_ID --repo sipsorcery-org/sipsorcery
   ```

   and the app's Apple ID from step 5, which isn't secret, as a variable:

   ```powershell
   gh variable set IOS_APP_APPLE_ID --repo sipsorcery-org/sipsorcery --body "<the app's Apple ID>"
   ```

   | Name | Kind | What |
   |---|---|---|
   | `IOS_DISTRIBUTION_P12_BASE64` | secret | `distribution.p12`, base64. |
   | `IOS_DISTRIBUTION_P12_PASSWORD` | secret | Its password. |
   | `IOS_PROVISIONING_PROFILE_BASE64` | secret | The `.mobileprovision`, base64. |
   | `APPSTORE_CONNECT_API_KEY_P8` | secret | The `.p8` file's text. |
   | `APPSTORE_CONNECT_API_KEY_ID` | secret | The key's ID. |
   | `APPSTORE_CONNECT_API_ISSUER_ID` | secret | The Issuer ID. |
   | `IOS_APP_APPLE_ID` | variable | The app's Apple ID, a number. |

   The signing secrets alone make the workflow sign the app; with the other four it uploads too.
   Workflows started from forks' pull requests don't get secrets, and this one doesn't run on pull
   requests at all, but anyone who can push to the repository can run a workflow that reads them.
   To limit that, put them in a GitHub *environment* with protection rules instead and add
   `environment:` to the job.

8. **Set up TestFlight.** In App Store Connect, the app, *TestFlight*, *Internal Testing*, **+**: a
   group with *Enable automatic distribution* ticked. A group like that gets every build uploaded
   after it was made, but builds from before can't be added to it; upload a new one. Internal
   testers have to be users on the team (*Users and Access*, with the Developer or Marketing role
   and access to this app), so an Apple account other than the developer one needs that invitation
   accepted first. Install TestFlight from the App Store on the iPhone, signed in with that account,
   and accept the TestFlight invitation there.

9. **Run it.** Push a change to this folder, or *Run workflow* from the Actions tab once the
   workflow is on master. When it's uploaded, Apple processes the build (usually minutes, sometimes
   longer), and then it shows in TestFlight on the phone. `Info.plist` answers the encryption
   questions with `ITSAppUsesNonExemptEncryption` set to `NO`. The answer given in App Store
   Connect was *standard encryption algorithms*, and it asked for no documents, so the encryption
   is exempt from export documentation, which is Apple's rule for `NO`. If the encryption changes
   or the app goes on sale in France, the questions need answering again; Apple says an app using
   exempt encryption might need a year-end self-classification report to the US government
   ([export regulations](https://developer.apple.com/documentation/security/complying-with-encryption-export-regulations)).

Phase 0 is done when the iPhone shows the app's screen with the run's build number.

## Incoming calls by push

While the app's open it's registered and calls ring it directly. Once it's suspended (seconds
after leaving the screen) it holds nothing open, so a server that does push wakes it with a VoIP
push: the app rings the call through CallKit at once, opens SIP, registers again, and the server
then sends the INVITE (PLAN.md section 3). The app puts its push token on every registration and
asks for a week's registration, since a suspended app can't refresh it; the log says whether each account's server does push (`the server wakes this phone by push` or
`calls reach this phone only while the app's open`). sipsorcery.com doesn't yet.

**Turning push on** (yours, in the Apple Developer account):

1. *Certificates, Identifiers & Profiles › Identifiers*, the app's ID (`com.sipsorcery.softphone`):
   tick **Push Notifications** and save. No certificate is needed: the key below does.
2. *Profiles*: edit the App Store profile (`Softphone App Store`), save it again so it picks up Push
   Notifications, download it, and put it in the `IOS_PROVISIONING_PROFILE_BASE64` secret as in
   step 7 of [Setting up TestFlight](#setting-up-testflight). The workflow builds with the push
   entitlement only when the profile has it (its log says `push: production`); with the old
   profile it warns and builds without push.
3. *Keys*, **+**: a key with **Apple Push Notifications service (APNs)** (*Sandbox & Production*).
   Download the `.p8` (once only) and note its *Key ID*; the *Team ID* is in *Membership details*.
   It's what the server will hold, and what the push test below needs. Keep it out of the
   repository.

**Trying the phone's half without the server.** Once a build with push is on the phone, open the
app once: its log has `push: VoIP token <hex>` (Share log). Then, from this folder:

```powershell
dotnet run --file push-test/send-voip-push.cs -- --key C:\path\AuthKey_KEYID.p8 --key-id KEYID --team TEAMID --token <hex> --name "Push test"
```

`--file` makes `dotnet run` run the script itself; without it, it picks up the app's project in
this folder and tries to start the app on a device.

- **Rings while locked:** lock the phone, wait a minute (the app's suspended and SIP's closed), and
  send it. The lock screen rings; with no INVITE coming, the call ends by itself about 10 s after
  the app has registered again. The log shows the push, SIP opening and registering, and the end.
- **Declined:** send it again and decline. The log says it's turned away if an INVITE comes.
- **Answered before the INVITE:** call the phone directly from the desktop softphone
  (`sip:<the phone's address>:<its SIP port>`, which the app's log shows as `SIP listening again on
  …`), and send the push while the desktop's calling. Answer on the lock screen: the desktop's
  INVITE, sent again until the phone's port is open, takes over the push's call and is answered,
  with audio both ways.

A TestFlight build takes pushes from APNs' production server (the tool's default); `400
BadDeviceToken` means the token and the server don't match, `403 InvalidProviderToken` the key ID
or team ID.

## When the workflow fails

- **"The iOS workload (...) wants Xcode X, which this runner image doesn't have"**: the iOS
  workload moved on to an Xcode the `xcode-27` image hasn't got yet (or has dropped). A newer
  image label, once GitHub adds one, or pinning the workload, fixes it.
- **"No Apple Distribution identity"**: the `.p12` lacks its private key, or the password secret
  is wrong.
- **"… doesn't have Push Notifications"** (a warning): the profile was made before Push
  Notifications was ticked for the App ID. The app still builds, without push; see
  [Incoming calls by push](#incoming-calls-by-push).
- **"SecKeychainItemImport: The user name or passphrase you entered is not correct"**: the
  password secret doesn't match the `.p12`. In the step's log a set secret shows as `***`, so a
  blank `P12_PASSWORD` means the secret is empty. macOS can't import a `.p12` openssl made with
  an empty password either: export it again with one.
- **Signing or profile errors from `dotnet publish`**: the profile must be an *App Store Connect*
  one, for the same App ID, made with the same certificate as the `.p12`. If the certificate was
  remade, the profile has to be too.
- **Upload errors** name what's wrong: an API key without access, `IOS_APP_APPLE_ID` not the app's,
  or a bundle ID that doesn't match the app in App Store Connect.
- **Uploaded, but nothing in TestFlight on the phone**: the build isn't in a group the tester is in.
  *Ready to Submit* means no group has it; a group with automatic distribution doesn't take builds
  uploaded before it existed, so upload a new one. *Waiting for Review* means it went to an
  external group or tester, which waits for Apple's Beta App Review; internal testers don't.
