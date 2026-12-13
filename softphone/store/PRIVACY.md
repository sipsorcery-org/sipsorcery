# SIPSorcery Softphone – privacy policy

*Draft, for review before it's published. Effective date: to be set.*

SIPSorcery Softphone ("the app") is a SIP phone for Windows. This policy says what it does with
your information. In short: it keeps your data on your PC, sends your calls only where you
direct them, and has no analytics, advertising or account with us.

## What stays on your PC

The app keeps these in your Windows user profile, and nowhere else:

- **SIP accounts**: server, username and password. Passwords are encrypted with Windows Data
  Protection (DPAPI), so only your Windows account can read them.
- **Contacts** you save, and **call history**: who you called or who called you, when, and for
  how long.
- **Call diagnostics** saved with a call's history entry: its SIP messages, media setup and
  quality figures.
- **A log** of the app's activity, which includes the full SIP messages of your calls.
- **Settings**, your device choices and the window's position.

Uninstalling the app removes them. You can also remove history entries, contacts and accounts in
the app at any time.

## What leaves your PC, and where it goes

- **Your calls.** Call setup (SIP) goes to the SIP server of the account you call from, or
  straight to the address you dial. The call's audio, video and text go to the other party, or to
  the servers your SIP provider uses to carry them. That's what makes the call; the app doesn't
  record it.
- **Registration.** For each SIP account you turn on, the app registers with that account's
  server, sending your username and authenticating with your password.
- **Gravatar pictures.** To show a picture beside an address, the app asks Gravatar
  (gravatar.com, run by Automattic) for the picture belonging to a SHA-256 hash of that address.
  The address itself isn't sent. This is on by default; turn off "Show Gravatar pictures" in
  Settings to stop it. See [Automattic's privacy policy](https://automattic.com/privacy/).
- **Plugins**, only when you turn them on in Settings and allow one: a plugin is a program on
  your PC that answers calls for you, such as an answering machine. A call it answers has the
  caller's address and the call's audio passed to it, on your PC. What it does with them (keeps
  a recording, or sends them to a speech or AI service) is up to that program, not this app.
- **Go live**, only when you use it: the call's mixed audio and video go to the WHIP endpoint you
  choose, which is Broadcast Box's public server (b.siobud.com) unless you change it. Anyone with
  the stream's link can watch.

## Microphone and camera

The app uses them for your calls, for "Your devices" tests and previews, and for Go live. Windows
asks your permission first, and you can turn access off in Settings, Privacy & security. Nothing
from them is stored or sent anywhere other than the call or broadcast you're making.

## What we don't do

No analytics, telemetry, crash reporting or advertising. No account with us, and no data sent to
us. We don't sell or share your information.

## Children

The app isn't directed at children under 13 and doesn't knowingly collect their information.

## Changes

If this policy changes, the new version will be published here with a new effective date.

## Contact

Questions about this policy: *(contact address or the repository's issues page)*.
