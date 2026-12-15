# SIPSorcery Softphone – privacy policy

*Effective date: 15 December 2026.*

SIPSorcery Softphone ("the app") is a SIP phone for Windows and for iPhone. This policy says what
it does with your information. In short: it keeps your data on your device, sends your calls
only where you direct them, and has no analytics, advertising or account with us.

## What stays on your device

The app keeps these on your device, and nowhere else: on Windows in your Windows user profile, on
an iPhone in the app's own storage.

- **SIP accounts**: server, username and password. On Windows, passwords are encrypted with
  Windows Data Protection (DPAPI), so only your Windows account can read them. On an iPhone
  they're encrypted with a key kept in the iPhone's Keychain, which stays on that iPhone.
- **Contacts** you save, and **call history**: who you called or who called you, when, and for
  how long.
- **Call diagnostics** saved with a call's history entry: its SIP messages, media setup and
  quality figures.
- **A log** of the app's activity, which includes the full SIP messages of your calls.
- **Settings** and your device choices (on Windows, the window's position too).

Removing the app removes them. You can also remove history entries, contacts and accounts in the
app at any time. On an iPhone, accounts, contacts, history and settings are included in your
iPhone's backups like other apps' data, but the passwords can't be read on another device.

## What leaves your device, and where it goes

- **Your calls.** Call setup (SIP) goes to the SIP server of the account you call from, or
  straight to the address you dial. The call's audio, video and text go to the other party, or to
  the servers your SIP provider uses to carry them. That's what makes the call; the app doesn't
  record it.
- **Registration.** For each SIP account you turn on, the app registers with that account's
  server, sending your username and authenticating with your password.
- **Finding a way through (STUN).** For calls that use WebRTC, the app asks a STUN server what
  your public internet address is, so the other party can reach you. It's Cloudflare's
  (stun.cloudflare.com) unless you change it in Settings › Network, where you can also turn it
  off. The STUN server sees your public address and nothing else.
- **Relayed calls (TURN)**, only if you turn on *Relay calls through Cloudflare TURN* in
  Settings › Network and give it your own Cloudflare TURN key. The app then asks Cloudflare's API
  (rtc.live.cloudflare.com) for relay passwords with that key, and a call's media may go through
  Cloudflare's relay servers on its way to the other party. The relay passes the media on as it
  arrives; it's encrypted end to end on WebRTC calls. See
  [Cloudflare's privacy policy](https://www.cloudflare.com/privacypolicy/).
- **Incoming calls on an iPhone (push).** So that the app can ring when it isn't open, the
  iPhone gives it a push address from Apple, and the app puts that address on its registrations.
  A SIP server that supports push, such as sipsorcery.com, keeps it with your registration and
  uses Apple's push service to wake the app when a call comes in. A server that doesn't support
  push ignores it.
- **Gravatar pictures.** To show a picture beside an address, the app asks Gravatar
  (gravatar.com, run by Automattic) for the picture belonging to a SHA-256 hash of that address.
  The address itself isn't sent. This is on by default; turn off "Show Gravatar pictures" in
  Settings to stop it. See [Automattic's privacy policy](https://automattic.com/privacy/).
- **Plugins** (Windows only), only when you turn them on in Settings and allow one: a plugin is a
  program on your PC that answers calls for you, such as an answering machine. A call it answers
  has the caller's address and the call's audio passed to it, on your PC. What it does with them
  (keeps a recording, or sends them to a speech or AI service) is up to that program, not this
  app.
- **Go live**, only when you use it: the call's mixed audio and video go to the WHIP endpoint you
  choose, which is Broadcast Box's public server (b.siobud.com) unless you change it. Anyone with
  the stream's link can watch.
- **Sharing the log**, only when you do it: on an iPhone, *Share log* hands a copy of the log to
  the app or person you pick in the share sheet. It includes your calls' SIP messages, so it shows
  who you called and when.

## Microphone, camera and local network

The app uses the microphone and camera for your calls, for "Your devices" tests and previews, and
for Go live. Your device asks your permission first, and you can turn access off at any time (on
Windows in Settings › Privacy & security, on an iPhone in Settings › Softphone). Nothing from them
is stored or sent anywhere other than the call or broadcast you're making.

On an iPhone the app also asks before it talks to devices on your local network, which it does
only to call phones and computers there, such as the desktop softphone on the same Wi-Fi.

## What we don't do

No analytics, telemetry, advertising or tracking, and no crash reporting of our own. No account
with us, and no data sent to us. We don't sell or share your information. (If you use a
sipsorcery.com SIP account, the sipsorcery.com service handles your registrations and calls as
your SIP provider; that's the service, not this app.)

## Children

The app isn't directed at children under 13 and doesn't knowingly collect their information.

## Changes

If this policy changes, the new version will be published here with a new effective date.

## Contact

Questions about this policy: open an issue on the app's repository,
<https://github.com/sipsorcery-org/sipsorcery/issues>.
