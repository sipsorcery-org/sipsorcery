# Store listing – draft

Text for Partner Center, to edit before it's used. The features are the ones the desktop app has
today ([../desktop/README.md](../desktop/README.md)); keep them in step.

## Product name

SIPSorcery Softphone *(placeholder: whatever name is reserved)*

## Short description

SIP audio and video calls for Windows: several calls at once, real-time text, and diagnostics
that show why a call sounds the way it does.

## Description

SIPSorcery Softphone makes and takes SIP calls, with audio and video, from your PC. Use it with
your SIP provider or PBX, or call another SIP phone directly by its address, with no server and no
account at all.

- Several calls at once: hold, switch between them, transfer, and see them all in a grid.
- Video calls with hardware decoding where your PC has it, and audio-only calls with live levels.
- Real-time text (RFC 4103) on any call, character by character as it's typed.
- Secure media (SRTP) on calls that offer it, with a lock that says so.
- A keypad for menus and voicemail (DTMF).
- Call history and contacts, kept on your PC.
- Several SIP accounts, each with its own registration.
- Diagnostics for when a call goes wrong: a SIP ladder of every message, the media's setup layer
  by layer, the streams each side agreed, and call quality graphs (loss, jitter, an estimated
  MOS) for both directions.
- Go live: broadcast a call to a WHIP endpoint. And network input: bring in a feed from OBS or
  ffmpeg over WHIP and send it into a call.

Built on SIPSorcery, the open-source .NET SIP and WebRTC library.

## What's new in this version

First release.

## Product features (up to 20, short)

- SIP audio and video calls
- Several calls at once, with hold and transfer
- Direct calls with no server or account
- Several SIP accounts
- Real-time text (RFC 4103)
- SRTP secure media
- DTMF keypad
- Call history and contacts
- SIP ladder, connection and stream diagnostics
- Call quality graphs and MOS estimate
- Broadcast a call over WHIP
- Network input from OBS or ffmpeg

## Search terms (up to 7)

softphone, SIP, VoIP, video call, SIP client, RTT, PBX

## Category

Business (or Productivity).

## Restricted capability: why it needs runFullTrust

> SIPSorcery Softphone is a Windows Forms desktop app (.NET) that hosts its interface in WebView2.
> It runs as a full-trust desktop process, as every packaged Win32 desktop app does, because it
> listens for incoming SIP calls and media on UDP and TCP sockets and uses the WebView2 runtime.
> It doesn't use full trust to do anything outside the app itself.

## Notes for certification

> No account or server is needed to test calls. The app makes direct SIP calls between two PCs,
> or two copies of the app on one PC:
>
> 1. Start the app from the Start menu. Then press Windows+R and run: softphone --profile b
>    That starts a second copy of the app, with its own settings and its own port.
> 2. In the second copy, click Manage accounts (under "Call from"): the note there gives the
>    address to call this copy on, and copies it.
> 3. In the first copy, paste the address into the dial bar and click Call (or Video call). The
>    second copy rings; answer it.
>
> If the PC's camera can only be used by one app at a time, the second copy shows no picture; the
> call still works. "Your devices" on the home screen tests the microphone, speaker and camera
> without a call. F12 opens the diagnostics panel.
>
> Windows asks for microphone and camera access the first time the app uses them. The app adds
> Windows Firewall rules for its own executable on install, so incoming calls aren't blocked.

*(If you'd rather the testers call a real number, give them a SIP account or an address that
answers, such as an echo test, here instead.)*

## Screenshots

Not made yet. At least one, 1366 × 768 or larger; up to 10. Good ones would be a video call with
the Active calls list, the grid with several calls, Call quality, and the SIP ladder. The
`--fake-media` and `--test-pattern` switches give a picture without a camera.

## Logos

`listing-images/AppTileIcon-300.png` (1:1 app tile icon) and `listing-images/BoxArt-2160.png`
(1:1 box art). No 9:16 poster art yet; it's optional.
