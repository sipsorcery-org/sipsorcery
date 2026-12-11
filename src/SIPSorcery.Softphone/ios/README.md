# Softphone v2 – iOS

The softphone for the iPhone, at phase 1 of [PLAN.md](PLAN.md): an app with one screen that calls
the desktop softphone on the same Wi-Fi, built, signed and put on TestFlight by a GitHub workflow,
with no Mac (phase 0, done).

The screen has an address, **Call** and **End**, **Mute** and **Speaker**, the codec to offer
(G.711 or G.722) and a **Test tone** switch (a beep each second in place of the microphone), how
the call is going (its codec, and whether the media is SRTP), the app's readings and its log. The
call is reported to CallKit, so it shows like a phone call (the status bar, the Dynamic Island,
the lock screen's call screen) and keeps going with the phone locked; its audio is native, through
`AVAudioEngine` with Apple's voice processing (echo cancellation, noise suppression, gain control).

With no debugger on the phone, the log is how to see what happened: SIP messages, the network, RTP
counts, the jitter buffer, CallKit, the audio session, route and engine, the levels each way every
5 s, the app coming and going, and anything that went wrong. **Share log** sends the log file (every launch, up to 4 MB)
with the share sheet: AirDrop or Mail it to the PC. The readings are the app's own CPU time
(`getrusage`), the thermal state, the battery and memory, every second; at the end of a call the
log sums them up, split by whether the app was on screen, in the background or the phone locked.

| File | What it is |
|---|---|
| [`PLAN.md`](PLAN.md) | The plan: architecture, media, push, phases, risks. |
| `SIPSorcery.Softphone.iOS.csproj` | The app: `net11.0-ios`, plain UIKit, referencing SIPSorcery. |
| `Info.plist` | iPhone only, portrait, the scene life cycle Xcode 27 requires; the microphone, camera and local network prompts' text; the `audio` and `voip` background modes (CallKit refuses calls without `voip`). The bundle ID and versions come from the `.csproj` and the workflow. |
| `Main.cs`, `AppDelegate.cs`, `SceneDelegate.cs` | The app's start and its one window; the log and readings started, and the app's comings and goings noted. |
| `MainViewController.cs` | The screen. The log view is TextKit 1 with non-contiguous layout, as TextKit 2 laid out the whole log for each line added. While a call is on the earpiece the proximity sensor turns the screen off at the ear, so a cheek can't press Mute or End. |
| `LocalNetwork.cs` | Whether iOS lets the app reach the local network: one byte to the Wi-Fi subnet's first address, at launch (so iOS asks then, not in a call) and at each call. |
| `Phone.cs` | One call at a time: the microphone permission, CallKit's actions, the SIP call, its audio and readings. Without CallKit, or if CallKit doesn't activate the audio session, it carries on without it. |
| `CallKitProvider.cs` | CallKit's provider and call controller: start, end, mute, and the audio session's activation. |
| `AudioIO.cs` | The microphone and speaker: `AVAudioEngine` with voice processing; a sink node copies the microphone into a ring on the I/O thread (a tap if the sink gives nothing), a send thread resamples it to the codec and sends; a source node at 16 kHz plays the jitter buffer. After the engine's configuration changes it waits for the burst to end, then carries on, starts the same engine again, or (failing that) builds a new one. Logs the levels and the I/O's regularity every 5 s. |
| `ClockSender.cs` | When the microphone gives nothing for 250 ms (none allowed, the engine restarting or given up), the send thread sends silence or the test tone by the clock, so the far end always gets audio. |
| `PlayPath.cs` | The speaker side's reading of the jitter buffer: 10 ms at a time, resampled to 16 kHz, in whatever sizes the I/O asks for. |
| `SipCall.cs` | A call to an address with no account: its own SIP transport on a dual-mode UDP socket, the offer (RTP/AVP with SDES keys, so SRTP when the far end takes them), the codec, sending 20 ms packets and decoding what arrives. With video, H.264 offered too. |
| `VideoCall.cs` | A call's video (**Video** on the screen) and what's measured of it, to the log every 5 s and for the whole call at its end. Phase 2 chose native video over a page in a WKWebView fed by the desktop's relay (PLAN.md section 2); the page path is in the history of PR 2001. |
| `FrameTimes.cs`, `DesktopClock.cs` | Their frames arriving and being shown, matched by RTP timestamp, against the audio's time from arriving to being heard, for lip sync; and the desktop's clock from its RTCP sender reports, shown beside their video (**Desktop clock**), so a screenshot beside the test pattern's clock gives the glass-to-glass delay. |
| `NativeReceive.cs`, `NativeSend.cs`, `NativeVideo.cs` | Their H.264 decoded by VideoToolbox and shown on an `AVSampleBufferDisplayLayer` as soon as it's decoded; our front camera from `AVCaptureSession` through VideoToolbox's encoder (Constrained Baseline, low-latency rate control); Picture in Picture for the video call on leaving the app. |
| `SystemCpu.cs` | The whole phone's CPU (`host_processor_info`), since Apple's media services capture, encode and decode in other processes. |
| `JitterBuffer.cs` | The first jitter buffer: reordering, loss concealment, and a delay that follows the network and the drift between the two clocks. When the speaker side stops for a while (a route change), it drops what piled up at once. |
| `Resampler.cs` | A polyphase windowed-sinc resampler between the hardware's rate and the codec's. |
| `RtpStats.cs` | Packets, loss and jitter (RFC 3550) of what arrives, for the log. |
| `ToneAudio.cs` | A stand-in for the microphone and speaker: sends a beep each second and reads the jitter buffer on a clock. Used when the audio engine won't start or there's no microphone. |
| `AppLog.cs`, `Readings.cs` | The log, and the readings: CPU (`getrusage`), the thermal state, battery and memory each second, and a summary at the end of each call split by on screen, in the background and locked. |
| `ThreadCpu.cs` | Each thread's CPU from Mach (`task_threads`, `thread_info`), added up by the thread's name, so the readings show where a call's CPU goes: every 10 s in the log file, and for the whole call at its end, with the kernel's part. Apple's audio I/O thread is shown with the time spent in our callbacks inside it. |
| `Steps.cs` | The time each step of the audio takes, as it runs in a call: resampling, encoding, sending (SRTP inside it), decoding, the jitter buffer, the speaker's reads. Logged every 10 s beside each thread's CPU, and for the whole call at its end. |
| `RuntimeCheck.cs` | What the runtime runs our code with: the methods CoreCLR interprets (from its own events), the ReadyToRun methods it uses, and each thread's quality of service. Logged every 10 s and after the bench. |
| `Bench.cs` | **Bench**: each step of a call timed on its own, in milliseconds per second of audio, hot and in bursts as a call does it, at three qualities of service (the performance cores, the call's own, the efficiency cores), with UDP sends over the loopback and to the LAN. The same file runs on a PC for comparison. |
| `../desktop/LibraryLog.cs` | (Linked, not copied.) SIPSorcery's warnings into the log, as on the desktop. |
| `Assets.xcassets/` | The app icon, 1024 px. Made by `make-icon.py`. |
| `make-icon.py` | Draws `../desktop/softphone.svg` with headless Edge (as `../store/make-assets.py` does) and cuts the iOS icon from it. Run it again if the icon changes. |
| [`../../../.github/workflows/softphone-ios.yml`](../../../.github/workflows/softphone-ios.yml) | The workflow that builds, signs and uploads it. |

## Calling the desktop

The desktop softphone takes direct calls with no account, on its SIP port (5060, or another if
something else has it, such as MicroSIP). Its home screen shows the address: *Direct calls reach
you at sip:192.168.1.20:5060*. Windows asks to let it through the firewall on its first run; it
needs that for private networks.

1. The first time the app opens, iOS asks to find devices on the local network: **Allow**.
   (Refused, the call can't reach the PC: *Settings › Privacy & Security › Local Network ›
   Softphone* turns it on. The log says which it is at launch and at each call.)
2. On the phone, type that address (or just `192.168.1.20:5060`) and tap **Call**. The first
   time, iOS asks for the microphone: **Allow** (refused, the far end hears the test tone).
3. Answer on the desktop.

A desktop softphone registered with a SIP server can be called there instead, such as
`alice@sipsorcery.com`: the signalling goes through the server and the audio straight between
the two on the Wi-Fi.

The desktop sends the first codec in the phone's offer that it has: G.711 offers PCMU and PCMA,
G.722 offers G.722 first. The **Test tone** switch works during a call.

As with any phone call under CallKit, the side button hangs up rather than locking the phone,
unless *Settings › Accessibility › Touch › Prevent Lock to End Call* is on. Locked, the call
carries on, and the lock screen's call screen has mute, the speaker and End.

## Building

- **On Windows**, `dotnet build -c Release -r ios-arm64` in this folder compiles the C#, which
  catches most mistakes, but makes no app: that needs Xcode.
- **On GitHub**, the `softphone-ios` workflow runs on every push to a branch that changes this
  folder, except master (a merge there would upload over the branch being tried) and tags, and from
  the Actions tab: *Run workflow*, for any branch. It runs on GitHub's `xcode-27` macOS
  runner, free for this public repository. With the secrets below it builds in Release for the
  phone, signs for the App Store and uploads to TestFlight. Without them it builds for the
  simulator, which still checks that the app and SIPSorcery compile and link for iOS.

The build number is the run number and attempt (`42.1`), since App Store Connect takes each number
once. The version, `0.0.1`, is `ApplicationDisplayVersion` in the `.csproj`.

A push builds on CoreCLR (ReadyToRun and the interpreter); *Run workflow* can pick NativeAOT
instead, uploaded as `42.1.1` (locally, `-p:SoftphoneRuntime=nativeaot`). The screen shows which
it is after the version. A call costs the same on both.

## Measuring the CPU

To see where a call's CPU goes: open the app, tap **Bench** (about 30 s; not during a call), then
make a G.722 call to the desktop for a minute or so, end it and tap **Share log**. The log has the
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

## When the workflow fails

- **"The iOS workload (...) wants Xcode X, which this runner image doesn't have"**: the iOS
  workload moved on to an Xcode the `xcode-27` image hasn't got yet (or has dropped). A newer
  image label, once GitHub adds one, or pinning the workload, fixes it.
- **"No Apple Distribution identity"**: the `.p12` lacks its private key, or the password secret
  is wrong.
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
