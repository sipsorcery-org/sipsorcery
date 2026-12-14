# Softphone on the App Store

What the first App Store release (1.0.0) needs: what's in the app already, and the steps in App
Store Connect, which are yours. Phase 7 of [PLAN.md](PLAN.md). The text below is a draft to edit
before it's used.

## In the app

- **Privacy manifest**: [Resources/PrivacyInfo.xcprivacy](Resources/PrivacyInfo.xcprivacy). No
  tracking. It gives the reasons App Store Connect asks for, for the APIs Apple lists: the .NET
  runtime's file timestamps, time since boot and free disk space, and the push address the app
  keeps in UserDefaults. Without it an upload gets an email from App Store Connect (ITMS-91053)
  and review can refuse the build.
- **Version 1.0.0** (`ApplicationDisplayVersion` in the `.csproj`). The build number is the
  workflow run's, as for every TestFlight build.
- **Export compliance**: answered in Info.plist (`ITSAppUsesNonExemptEncryption`), so App Store
  Connect doesn't ask.
- **IPv6-only networks** (guideline 2.5.5), which App Review tests on: [README.md](README.md#ipv6-only-networks-nat64).
- **Permissions**: the microphone, the camera and the local network each say why they're asked
  for (Info.plist).
- **Account deletion** (guideline 5.1.1(v)) doesn't apply: the app creates no accounts. Accounts
  are made with a SIP provider and entered in the app.
- **Privacy policy**: [../store/PRIVACY.md](../store/PRIVACY.md), one policy for the Windows app
  and the iPhone's.

## In App Store Connect (yours)

The app record is already there for TestFlight. For the release:

1. **The privacy policy at a public URL.** Publish PRIVACY.md once its effective date and contact
   are filled in. The file's page on GitHub on master will do, or a page on sipsorcery.com. Give
   the URL in App Information (*Privacy Policy URL*). The Microsoft Store listing needs one too:
   the same URL serves both.
2. **App Information**: the name, the subtitle, the category (below), *Content Rights* (the app
   shows no third-party content of its own), and the age rating questionnaire. The app lets
   people talk to anyone they call, by voice, video and text, and has no content of its own:
   answer the questionnaire's questions on communication between users accordingly, and the rest
   *None*.
3. **Pricing and Availability**: free. **Leave China mainland out of the countries and regions.**
   The app uses CallKit, which isn't allowed in apps on the App Store in China, and App Review
   refuses a CallKit app offered there.
4. **App Privacy**: the policy's URL, and the answers to the data questions (below).
5. **The 1.0.0 version**: screenshots, the promotional text, the description, the keywords, the
   support URL (the repository's issues page will do), and the copyright line.
6. **The build**: one built with version 1.0.0. A push to any branch but master builds one, and
   so does *Run workflow* on master once everything for the release is merged there
   ([README.md](README.md#building)). Pick it under *Build* once TestFlight has processed it.
7. **App Review Information**: your contact details, the demo account, and the notes (below). If
   App Review can't place a call, it refuses the app, so the demo matters most.
8. **Submit**, with *Manually release this version*, so it goes on sale when you say.

## The listing

**Name** (30 characters at most): SIPSorcery Softphone

**Subtitle** (30): SIP voice and video calls

**Category**: Business; secondary, Utilities.

**Promotional text** (170): Calls through your SIP provider or PBX, or straight to another SIP
phone. Incoming calls ring like any phone call, even with the app closed.

**Description**:

> SIPSorcery Softphone makes and takes SIP calls, with audio and video. Use it with your SIP
> provider or PBX, or call another SIP phone directly by its address.
>
> - Calls ring and show like any phone call, on the lock screen too, where you can answer, mute,
>   use the speaker and hang up.
> - Incoming calls when the app isn't open, with a SIP server that supports push (sipsorcery.com
>   does).
> - Audio with Opus or G.722, and video calls.
> - Two calls at once: hold one, switch between them, transfer.
> - The speaker, Bluetooth headsets and AirPods.
> - A keypad for menus and voicemail (DTMF), and real-time text, character by character as it's
>   typed.
> - WebRTC calls that get through home routers and mobile networks, with an optional relay
>   through your own Cloudflare TURN key.
> - Several SIP accounts, call history and contacts, kept on your phone.
> - Diagnostics for when a call goes wrong: every SIP message, the media's setup, and the call's
>   quality both ways.
>
> Built on SIPSorcery, the open-source .NET SIP and WebRTC library.

**Keywords** (100, commas and no spaces after them):
sip,voip,softphone,webrtc,pbx,video call,phone,calls,dialer,opus,sip client,rtp,intercom,voice

Keep Apple's own names (CallKit, FaceTime) out of the keywords and the promotional text: App
Review refuses Apple trademarks used as keywords.

**Screenshots**: one set for iPhone is enough, either 6.9-inch (1320 × 2868 or 1290 × 2796) or
6.5-inch (1284 × 2778 or 1242 × 2688), up to ten. An iPhone 14's screenshots (1170 × 2532) scaled
to 1284 × 2778 fit the 6.5-inch slot. Use sample names and addresses, as the Windows screenshots
do ([../store/LISTING.md](../store/LISTING.md#screenshots)): the call screen, the keypad, a video
call, an incoming call on the lock screen, contacts and history, and the diagnostics.

## App Privacy

Apple counts data as collected when it leaves the phone and you, or a partner of yours, can get at
it longer than it takes to serve the request. Your answers, but on that rule:

- **The app itself sends you nothing.** No analytics, no crash reporter of its own, no account.
- **Calls, STUN, the relay, Gravatar, Go live, a shared log**: they go to the other party, to the
  servers the user chooses, or to services the user turns on, as the policy says. None of them
  comes to you.
- **sipsorcery.com** is the one question: it's your service, and a phone registered to it leaves
  there its SIP username, its address, its push address and the calls' records. If the listing
  presents sipsorcery.com as the app's service (the description says it supports push), declare
  what it keeps, as *App Functionality*, linked to the user, not used for tracking: **Identifiers ›
  User ID** (the SIP username), **Identifiers › Device ID** (the push address), and **Usage Data ›
  Other Usage Data** (call records) if it keeps them. If sipsorcery.com is just one SIP provider
  among others, which the app treats the same, *Data Not Collected* holds, and the policy says
  so already.

Whichever you choose, the manifest's *collected data* list stays empty: App Store Connect's
answers are what the App Store shows.

## The demo, and the notes for App Review

App Review needs a call it can make and one it can receive. A softphone with no account to try it
with is refused (guideline 2.1). So, before submitting:

- **A demo account**: a sipsorcery.com SIP account made for the review, with nothing else on it.
- **Something that answers**: a second account that answers calls by itself for the weeks the
  review may take. The desktop softphone with the AnsweringMachine plugin, registered to that
  account on a PC that stays on, is one way; try it with a WebRTC call from the phone first.
- **A short screen recording** of a call coming in on the locked phone, answered and hung up,
  linked from the notes. A reviewer often can't arrange an incoming call.

The notes, to paste under *App Review Information* with the names filled in:

> Softphone is a SIP (VoIP) phone. It needs a SIP account, or a SIP address to call; it doesn't
> create accounts.
>
> 1. Open Accounts, add this account and save: server sipsorcery.com, username [demo username],
>    password [demo password]. It shows as registered.
> 2. Call [answering account]@sipsorcery.com from the dial bar. It answers by itself; you can
>    talk, use the keypad, put it on hold and hang up.
> 3. Incoming calls ring through CallKit, also with the app closed (a VoIP push from
>    sipsorcery.com). This recording shows one: [link].
>
> Background modes: voip (PushKit, for incoming calls, and CallKit) and audio (a call carries on
> with the phone locked or the app in the background). The app asks for the local network only
> when it calls a phone or computer on the same Wi-Fi.
>
> The app works on IPv6-only networks: sipsorcery.com is reached through the network's NAT64.

## After approval

Release it. The iPad comes after ([PLAN.md](PLAN.md#what-the-ipad-adds)).
