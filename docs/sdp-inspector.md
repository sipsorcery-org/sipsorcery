# SDP inspector – plan

A tool for looking at the SDP negotiations between SIPSorcery and another endpoint, where the
offers and answers, and the state they leave each media stream in, come first, and the media
itself comes second. It was written on 21 December 2026 from master at `e08bec778`. Line numbers
are as of that commit. Where something was found by reading the code and not by running it, it
says so.

**Where it's got to** (22 December 2026): step 0, the stream snapshot (`RTPSession.GetMediaSnapshot`),
and step 1, a record per description (`RTPSession.OnDescriptionSet`), are done, both marked
`SIPSORCERY002` as open question 1 suggests. [4.1](#41-a-snapshot-of-the-streams-step-0) and
[4.2](#42-a-record-per-description-step-1) say where they differ from the sketches. Step 2,
`sipsorcery sdp explain`, step 3, the trace and the read-only page (`sipsorcery sdp view`),
step 4, `sipsorcery sdp lab` (loopback and SIP, live, with controls), and step 5, its browser and
WHIP modes and the *peer says* layer, are done; their [steps](#6-steps) say where they differ.
The page has since been made simpler: it opens as [four lanes](#310-the-four-lanes), and the screen
of [3.1](#31-the-screen) is its Details. Step 6, the packet counters (`MediaStream.GetCounters`,
[4.3](#43-counters-step-6)) and the rules that hold them against what was agreed
([3.2](#32-layers-and-mismatches)), is done. Steps 7 and 8 aren't started.

## Summary

- **Why.** Offer/answer, and renegotiation above all (re-INVITEs, UPDATEs, `negotiationneeded`),
  is now the most involved part of the library: the [SDP refactor](sdp-negotiation-refactor.md)
  found nineteen places (S1–S19) where it broke the standards. The questions people bring in
  issues are nearly always about the state a negotiation left behind: which codec each side
  sends after the re-INVITE, why video was answered with port 0, whether hold stopped our RTP,
  which header extension IDs are in use on which m-line. Today the answers come from three places
  that each have part of it: the softphone's Streams tab (call first, SIP only, rebuilt from the
  SDP on the wire, so it can't say *why*), the golden transcripts (exact, but test only, text
  only, and without header extensions), and debug logs.
- **The inversion.** The softphone puts a call on screen and keeps the diagnostics behind a tab.
  The inspector puts the negotiation on screen: the offers and answers down the left, a grid of
  **streams × exchanges** in the middle, each cell what that stream became after that exchange,
  and one cell's details on the right. Media is a level meter or a thumbnail inside a stream's
  row, there to show the state is real, not to be watched.
- **Three layers per stream, and a fourth for a peer that can tell us.** *Intended*: what our
  side asked for (tracks, codec preferences, direction). *Agreed*: what the negotiator decided
  and the session applied. *Observed*: what the packets show (payload types, SSRCs, header
  extension IDs, packets each way). And for a browser, *peer says*: its transceivers'
  `currentDirection`, `getParameters()` and `getStats()`. Where two layers disagree there's a
  bug on one side or the other, and the inspector flags it.
- **From the library, not the wire.** `SdpNegotiator` already records every decision (an m-line
  rejected and why, telephone-event kept or dropped, the FEC choice, the SDES mode, the
  direction an answer narrowed) in `SdpNegotiationResult`, but it's internal. Steps 0 and 1 make
  a read-only copy of it and of each stream's state public, so the inspector shows what
  SIPSorcery decided rather than a guess from the SDP.
- **Where it lives.** A new `sdp` noun on the `sipsorcery` CLI: `sdp explain` (offline: paste
  SDP, get the answer, the state and the standards checks in the terminal or as `--json`),
  `sdp view` (open a trace file in the page) and `sdp lab` (live sessions against a SIP
  endpoint, a browser or another SIPSorcery session). The page is plain HTML and ES modules
  embedded in the CLI, served on localhost, as `webrtc browser-test` already does.
- **Traces.** Everything the inspector shows comes from a JSON-lines trace. Any application can
  write one from the library's new event (the softphone will), the inspector opens it, and a
  redacted trace attached to a GitHub issue replaces pasted logs.
- **Golden tests.** The stream snapshot the inspector shows is the one the golden transcripts
  print, moved into the library, and the standards checks are the golden harness's, shared. A
  sequence run in the inspector can be saved as a golden test.
- **Steps.** Nine, each one PR: two in the library first (no behaviour change), then the CLI
  and the page ([section 6](#6-steps)).
- **Not.** A softphone, an SFU monitor, an SDP editor for production, or Wireshark. It drives
  and records negotiations; it plays no media out loud by default.

## 1. What it's for

The questions it should answer at a glance, from the people who ask them:

1. **Triage of an issue with pasted SDP.** "What does SIPSorcery answer to this offer, with a SIP
   `RTPSession` that has PCMU and PCMA? With an `RTCPeerConnection` that has audio and video?"
   Offline, no network ([3.5](#35-modes), offline).
2. **Interop debugging.** "Asterisk re-INVITEs with `a=sendonly`: what did we answer, and did we
   stop sending?" "Chrome added a second video transceiver: which m-line, which MID, which SSRC,
   and is our receiving side ready for it?" "After the re-offer, did Opus's payload type change
   (S13)?" "Firefox's answer narrowed video to `recvonly`: are we still sending?"
3. **Header extensions.** "Which `a=extmap` IDs did each side agree on each m-line? Is the far
   end sending one we didn't agree? Are we writing transport-wide-cc on every packet?"
4. **Security.** "Is this stream DTLS-SRTP or SDES? Are the keys in place? Did best-effort SDES
   settle on plain RTP?"
5. **Transport.** "Which m-lines are in the BUNDLE group, which are rejected, which address is
   each stream sending to?"
6. **Writing tests.** "Turn what I just did into a golden test."

The unit is the **exchange** (one offer and its answer, or an offer that failed), and the thing
whose life we follow is the **stream** (one m-line, by its index and MID).

## 2. What there is now

### 2.1 The softphone's diagnostics

`src/Softphone/shared/StreamLog.cs` (354 lines) collects every INVITE, UPDATE, their responses and
any ACK with SDP as the transport traces them, and `Build()` pairs them into exchanges, labels
them ("Hold", "They added video", "Transfer: called Dave") and works out the streams as the last
answer left them. The page (`desktop/wwwroot/streams.js`, 631 lines) shows:

- **Streams**: one row per m-line with its network, profile (and SRTP or not), codec, the
  direction each side said, and this second's packets each way.
- **Offers/answers**: the list of exchanges and, for the one picked, the offer and answer side by
  side, each line marked against the same side's previous SDP (unchanged, changed with what it
  was, new, removed). This diff is the best part and the inspector should take it.
- **Timeline**: lanes per stream over time, with keypad tones.

What it can't do, by design: it's SIP only, it lives inside a call-first app that ships to the
stores, and it reads the SDP off the wire with its own parser, so it sees what was answered but
not why (whether a line was rejected for crypto or for codecs, whether telephone-event was kept
because the track can send DTMF). It shows no header extensions, RTCP feedback, SSRCs or BUNDLE,
and its observed side is a packet count.

### 2.2 The golden harness

`test/unit/net/SDP/Golden` drives real sessions through offer/answer sequences and writes a
transcript per test (`Expected/*.txt`, 96 of them, SIP and WebRTC).

- `SdpGolden.Snapshot` (`SdpGolden.cs:131`) prints each stream: MID, local and remote direction,
  the agreed formats with fmtp and RTCP feedback, the far end's fmtp where it differs, the
  telephone-event payload types, the sending format, security (plain, srtp, plain agreed,
  waiting for keys), FEC, RTCP open or closed, and the destinations. It reads members that are
  partly internal (through `InternalsVisibleTo("SIPSorcery.UnitTests")`).
- The standards checks (`CheckAnswer`, `CheckReoffer`, `CheckRemoteAnswer`, `CheckSignalling`,
  `CheckFingerprints`, `CheckH264PacketizationMode`, and the payload type tracker for S13) mark a
  transcript with the S-number, clause and what's wrong.
- `SessionState.Capture` goes further, naming the objects a session holds, to prove that a
  description that fails changes nothing (S1).

This is the inspector's model in text form, and it's exact. Its gaps: no header extensions, no
SSRCs or CNAME, nothing about the transport (BUNDLE, ICE, DTLS), and it can only be read by
running the tests.

### 2.3 The CLI and the browser harness

- `sipsorcery webrtc browser-test` (`src/SIPSorcery.Cli/Commands/webrtc`) serves a page on a
  local listener, takes its offer by WHIP and its flattened `getStats()` by POST, and reports
  both sides' numbers next to each other. That's the plumbing the inspector's browser mode needs,
  and the CLI's `--json` and exit-code conventions suit `sdp explain`.
- `test/browser/wwwroot/harness.html` is a browser peer that a test drives function by function:
  `addAudio`, `addVideo`, `setDirection`, `stopTransceiver`, `createDataChannel`, `createOffer`
  with an ICE restart, and readers for its transceivers (`mid`, `direction`,
  `currentDirection`). The inspector's browser side is that page with buttons.

### 2.4 The library

Found by reading the code, not by running it.

- **Most of a stream's state can be read publicly**, through `AudioStreamList`, `VideoStreamList`
  and `TextStreamList`: the MID, `LocalTrack` and `RemoteTrack` with their `StreamStatus` and
  `Capabilities`, the telephone-event payload types, `LocalTrack.Ssrc`, `RemoteTrack.Ssrc`
  (learnt from the first packet) and `SdpSsrc`, the destinations, the RTP channel's ports,
  `FecEncoder` and `FecDecoder`, `IsNackAgreed`, `CanRequestKeyFrame`, `IsSecurityContextReady()`
  and `SrtpErrors`.
- **Some can't.**
  - What a stream sends: `VideoStream.sendingFormat` is private. `AudioStream.NegotiatedFormat`
    is public but set by the first send after a negotiation, so it's stale until then, and
    `GetSendingFormat()` works it out again and throws when there's none.
  - The codec preferences, the offer agreement, the direction before an answer narrowed it,
    `RejectedInAnswer`, `IsPlainRtpAgreed`, the MID and transport-wide-cc send IDs and
    `RtpFecPayloadTypes` are internal.
  - `GetOrCreateSrtpHandler()` is public, but it creates a handler, so it can't be used just to
    look.
- **Almost nothing raises an event when it changes**: a direction, a remote SSRC (learnt, or
  cleared by an RTCP BYE), the SRTP keys being ready. What there is: `OnRemoteDescriptionChanged`,
  `On{Audio,Video,Text}FormatsNegotiated`, `OnTimeout`, `OnRtpEndPointSwitched`, `OnRtcpBye`,
  `OnRtpHeaderReceived`, `OnRtpPacketReceived(ByIndex)`, and on a peer connection
  `onnegotiationneeded`, `onsignalingstatechange`, `ontrack`, `ondtlsstatechange` and
  `ondatachannel`. Nothing is raised for a packet sent.
- **`OnRemoteDescriptionChanged` comes too early for a peer connection.** It's raised inside the
  base class's `SetRemoteDescription` (`RTPSession.cs:1955`). `RTCPeerConnection` carries on
  afterwards: it updates the MID and transport-wide-cc send IDs, raises the track events and
  sets the signalling state (`RTCPeerConnection.cs:1382` on). A snapshot taken in that event is
  incomplete for WebRTC.
- **The negotiator's decisions are thrown away.** `SdpNegotiationResult` and everything in it are
  internal. `SetRemoteDescription` uses it (`RTPSession.cs:1730`) and drops it. Nothing in
  `SdpNegotiator` logs. `RTPSession` logs a failed description and rejected lines at Warning, and
  declined lines at Debug.
- **Header extensions aren't negotiated by the negotiator.**
  - `SdpBuilder.AddHeaderExtensions` (`SdpBuilder.cs:226`) picks the `a=extmap` lines, and only
    for the WebRTC profile: a SIP `RTPSession` offers none (`SipSdpProfile.UsesHeaderExtensions`
    is false). `RTPSession` then rewrites the local IDs from what was built
    (`RTPSession.cs:1256`), and `RTCPeerConnection` records the remote ones.
  - The parser knows six extensions: abs-send-time, abs-capture-time, audio level, video
    orientation, transport-wide-cc and MID (`RTPHeaderExtension.cs:31`). Any other `a=extmap` line
    (rid, repaired-rid, playout-delay, toffset) is kept as an extra attribute on its
    m-line (`SDP.cs:709`): it round trips, but it isn't in `HeaderExtensions`.
  - `a=extmap-allow-mixed` isn't handled anywhere, and IDs above 14 are skipped when sending.
  - On the wire, MID is written until a receiver report covers our SSRC, and transport-wide-cc
    is written on every packet once agreed. abs-capture-time is written by the stream with the
    first packet of a frame, about once a second. The others are written only if the application sets
    a value (`SetRtpHeaderExtensionValue`). Received known extensions are raised through
    `OnRtpHeaderReceived`.
- **RTCP feedback** is parsed per format (`SupportedRtcpFeedbackMessages`) and acted on for video
  only (NACK, PLI and FIR). The `transport-cc` and `goog-remb` feedback lines aren't acted on, and
  transport-wide-cc follows the header extension. `a=rtcp-mux` is negotiated per stream on a SIP
  session: an answer takes it whenever it's offered, and an offer asks for it where the stream is relayed
  through TURN, `RtpSessionConfig.IsRtcpMultiplexed` is set, or it's already agreed. The WebRTC profile always writes it, and doesn't check that the remote SDP has it.
  `a=rtcp-rsize` isn't supported.
- **The WebRTC objects.** `RTCRtpTransceiver` has `mid`, `kind`, `Stream` and
  `setCodecPreferences`, but no `direction` or `currentDirection`, and the preferences can't be
  read back. Data channels expose `id`, `label`, `ordered`, `protocol` and `readyState`. The
  SCTP ports aren't public.

Several of these are things the inspector exists to show. A few may be worth fixing on their own
([open question 6](#9-open-questions)).

## 3. The design

### 3.1 The screen

This is the page as it was planned and built in steps 3 to 5. It put too much on one screen to see
what an SDP did to the streams, so it's now `details.html`, a click from the
[four lanes](#310-the-four-lanes).

```
┌ sipsorcery (RTCPeerConnection) ⇄ Chrome · stable · ICE connected host/udp · DTLS client · BUNDLE 0 1 2 3 ──────────────┐
│ EXCHANGES                 │ STREAMS        #1 call  #2 hold  #3 resume  #4 +video    │ video · mid 2 · after #4        │
│ #1 ↓offer ↑answer  Call   │ audio mid 0    ⇄ opus   → opus   ⇄ opus     ⇄ opus       │ Layers  SDP  Decision  Ext  Rx  │
│ #2 ↑offer ↓answer  Hold   │ video mid 1    ⇄ VP8    → VP8    ⇄ VP8      ⇄ VP8        │             ours  agreed  seen  │
│ #3 ↑offer ↓answer  Resume │ video mid 2                                ← VP8 ● ⚠     │ direction   recv  ←       ↓ 0/s │
│ #4 ↓offer ↑answer  +video │ data  mid 3    ✓ sctp   ✓        ✓          ✓            │ ⚠ agreed 4 s ago, nothing in    │
│    ▸ 1 mismatch           │ ▁▂▃▅▆ level, thumbnails: small, last                     │                                 │
└───────────────────────────┴──────────────────────────────────────────────────────────┴─────────────────────────────────┘
```

- **Session bar**: who's on each side, the signalling state, ICE (state and the selected pair's
  types), DTLS role, SCTP, the BUNDLE group, `rtcp-mux`.
- **Exchanges**: one row per offer/answer: who offered, in which message (for SIP: INVITE, 200,
  ACK, UPDATE, re-INVITE without SDP), a label as the softphone makes it, the result
  (`OK`, `AudioIncompatible`, 488), how long the answer took, and badges for standards marks and
  mismatches. Picking one moves the grid's highlighted column.
- **Streams × exchanges**: a row per m-line (index, kind, MID), a column per exchange. A cell
  says the direction pair at a glance (⇄ both ways, → we send only, ← we receive only, ◦
  inactive, struck through: rejected or port 0, blank: not yet), the codec being sent, a dot if
  the exchange changed it, ⚠ for a mismatch, and the S-number for a standards mark. This grid is
  the point of the tool: the life of every stream across every renegotiation, on one screen.
- **Detail** for the picked cell, in tabs:
  - **Layers**: the table in [3.2](#32-layers-and-mismatches).
  - **SDP**: this m-line's offer and answer text side by side, diffed against the same side's
    previous SDP (the softphone's diff), the session-level lines and other m-lines folded. A
    standards mark sits on the line it's about.
  - **Decision**: the negotiator's record for the m-line, in words: "Accepted: agreed 111
    opus/48000/2, 0 PCMU/8000; telephone-event 126 kept (the track can send DTMF); direction
    narrowed sendrecv → recvonly by the answer; SDES not in use (DTLS-SRTP)". For a failure:
    which m-line failed the description and with what.
  - **Extensions**: each `a=extmap` URI with the ID each side offered and answered, the direction
    attribute if any, whether SIPSorcery writes it on packets it sends and reads it from packets
    it receives, and the IDs actually seen each way.
  - **Rx/Tx**: packets per second each way by payload type and SSRC, RTCP reports, NACK, PLI and
    FIR counts, SRTP failures. The media preview, if there is one, is here and in the row.

### 3.2 Layers and mismatches

Per stream, after each exchange:

| | Intended (ours) | Agreed | Observed | Peer says (browser) |
|---|---|---|---|---|
| Direction | track's direction | ours / theirs, and the effective send and receive | packets ↑ and ↓ | transceiver `direction`, `currentDirection` |
| Codecs | track capabilities, codec preferences | agreed list each way, sending format, fmtp each way | payload types seen ↑ and ↓ | `getParameters().codecs`, outbound codec in `getStats` |
| DTMF | track can send DTMF | telephone-event PT each way | RFC 4733 packets | — |
| Extensions | what we offer | ID and URI per side | IDs seen per packet ↑ and ↓ | `getParameters().headerExtensions` |
| RTCP feedback | what we offer | `a=rtcp-fb` agreed per format | NACK, PLI, FIR, TWCC sent and received | — |
| SSRCs | ours, CNAME | theirs from `a=ssrc` if given | SSRCs seen ↓ | `getStats` SSRCs |
| FEC, RTX | offered | RED/ULPFEC PTs, RTX `apt` | RED/ULPFEC packets | — |
| Security | DTLS or SDES config | DTLS-SRTP, SDES suite, plain agreed | SRTP auth failures | DTLS state, SRTP cipher |
| Transport | — | destination, control destination, BUNDLE tag | remote address packets come from | selected candidate pair |

Mismatches the inspector flags, each with the layers it compares:

1. **Receiving what we didn't agree to receive**: the agreed direction says no packets in
   (we're `sendonly` or `inactive`, or the line is rejected), and they keep coming past a grace
   period. A far end ignoring hold.
2. **Not sending what we agreed to send**: we're `sendrecv` or `sendonly`, the track has a
   source, and nothing has left for some seconds. Our bug, or the application's.
3. **A payload type outside the agreed set** for its m-line, either way.
4. **A header extension ID that wasn't agreed** for the m-line, in a packet either way. RFC 8285
   has a receiver ignore an element it doesn't recognise, so it's a warning, not an error.
5. **The sending format isn't the one the rules say** (the first agreed one, unless codec
   preferences or the application chose another).
6. **The peer's view differs from ours**: its `currentDirection` isn't the mirror of ours, its
   outbound codec isn't in the agreed set, its header extension IDs aren't the agreed ones.
7. **Keys**: SRTP failures once the keys are in, or a stream we think is secure with packets that
   don't authenticate.
8. **Standards marks**: the golden checks, on every exchange either side made
   ([3.6](#36-standards-checks)).

*As built (step 6).* `SdpPacketWatch` has rules 1 to 5 and 7, and `SdpBrowserView` rule 6. What was agreed
is always the library's snapshot from the exchange, never the live session or the SDP's text. Each rule
says how bad it is:

| | On the arrow | In the box |
|---|---|---|
| Theirs, or ours, isn't agreed (1) | red | bad |
| None from us for 5 seconds, with something to send (2) | hollow | bad |
| None from them for 5 seconds: they may have nothing to send | hollow | to check |
| A payload type that wasn't agreed (3) | red | bad |
| A header extension ID that wasn't agreed (4) | — | to check |
| We send in another codec than the first agreed (5) | — | to check |
| The browser's own view differs (6) | — | to check |
| Theirs can't be decrypted (7) | red | bad |
| The lab has no encoder for the format | hollow | said, and not a problem |

- **Three seconds' grace** after an exchange before a packet is held against it: it can be one sent before
  the far end had the answer. A rule then looks at the last five seconds, so what's put right clears itself.
- **Nothing's said** while an offer waits for its answer, while the connection's coming up, or once it's lost:
  no packets then says nothing about the SDP.
- **Rule 7** reads the stream's authentication failures, not every packet that couldn't be decrypted: a
  replayed packet isn't a key that doesn't match.
- **Rule 5** compares with the first codec in the agreed list, telephone events, comfort noise and repair
  formats left out. A codec chosen in the lab's controls is first in the next offer, so it's no exception.

### 3.3 Where the data comes from

All from the library, through public read-only types ([section 4](#4-library-changes)):

- **A snapshot of a session's streams** at any moment: what `SdpGolden.Snapshot` prints today,
  plus header extensions, RTCP feedback, SSRCs and CNAME, BUNDLE and the transport.
- **A record per description set**, local or remote, offer or answer, whether it succeeded or
  failed: the SDP, the result, the negotiator's decision per m-line, and the snapshot after.
- **Per-stream counters** for the observed layer: packets and bytes each way by payload type
  and SSRC, the header extension IDs seen each way, the last packet's time.

The inspector never parses SDP to find out what was agreed. It parses SDP only to diff and to
display it.

### 3.4 Traces

The page shows a trace, live or from a file: JSON lines, one event per line.

- A header: the format name and version, the library version, when, each side's description
  (SIPSorcery's session type and profile; the far end's user agent or browser).
- `description`: local or remote, the SDP type (offer, answer, pranswer, rollback), the SDP
  text, the SIP message it came in (method, status, CSeq) when there is one, the result, and the
  decision per m-line.
- `snapshot`: the streams after a description, and whenever the session changes them outside
  negotiation (a track added, a direction set, `RequireRenegotiation` going true).
- `observed`: in a lab, what the packets are doing, looked at once a second and written when that changes, or
  every ten seconds when only the counts have. For each stream: `in` and `out` (`Waiting`, `Flowing`, `Quiet`,
  `Idle`, `Wrong`, or left out where none's agreed and none's going), `checks` (`severity`, a `note` for the
  arrow, `text` for the box), and the `counters`. The page only draws the verdicts: the words are the CLI's.
- `peer`: once a second for a browser, its transceivers, parameters and stats, as the page
  flattens them.
- `transport`: ICE, DTLS and SCTP state changes.
- `note`: anything else worth a line (an RTP timeout, an RTCP BYE, a tone).

**Redaction.** SDP carries IP addresses, ICE credentials, fingerprints and SDES keys, and SIP
messages carry addresses of people. Saving a trace redacts by default, as the golden harness's
`NormaliseSdp` does: addresses to the documentation ranges (192.0.2.0/24, 2001:db8::/32) kept
consistent within the trace, `ice-ufrag`, `ice-pwd`, `a=crypto` keys and fingerprints masked,
SIP URIs reduced to their host part. Unredacted is an option the user has to pick.

### 3.5 Modes

| Mode | Our side | Their side | Peer says | Command |
|---|---|---|---|---|
| **Offline** | a profile: a SIP `RTPSession` or an `RTCPeerConnection` with given tracks, codecs and config | SDP pasted or loaded, one after another | — | `sdp explain`, and Paste in the page |
| **Loopback** | a profile | another SIPSorcery session in the same process, with its own profile | its snapshot | `sdp lab --loopback` |
| **SIP** | a `SIPUserAgent` calling or answering | any SIP endpoint: Asterisk, FreeSWITCH, Linphone, pjsua, a PBX, a phone | — | `sdp lab --sip` |
| **Browser** | an `RTCPeerConnection` | the browser that opens the page's link: Chrome, Edge, Firefox, Safari | transceivers, `getParameters()`, `getStats()` | `sdp lab --browser` |
| **WHIP/WHEP** | an `RTCPeerConnection` | OBS, GStreamer `webrtcbin`, Pion, any WHIP client | — | `sdp lab --whip` |
| **View** | from the trace | from the trace | from the trace | `sdp view <file>` |

- **Profiles** are named presets matching the golden corpus's sessions ("SIP audio PCMU/PCMA",
  "SIP audio and video", "SIP with SDES", "WebRTC audio and video", "WebRTC data channel only")
  or a small JSON file: tracks with their codecs and directions, `RtpSessionConfig` flags
  (SDES mandatory or best effort, rtcp-mux, BUNDLE policy), codec preferences.
- **Offline** runs the real sessions, as the golden tests do, and sends nothing. It's the
  triage tool: paste the SDP from an issue, pick the profile nearest the reporter's code, see
  what SIPSorcery does. `sdp explain` prints the transcript in the golden format, standards marks
  included, or the trace as `--json`.
- **Loopback** sees both sides' internals, so it can check our offer against our own answer.
  It's useful for showing a sequence, but as `webrtc browser-test`'s header says, two copies of
  the same code agree on their shared mistakes: the browser and SIP modes are the real checks.

### 3.6 Standards checks

The golden harness's checks move to one source file that both the unit tests and the CLI compile
(a linked `<Compile>` item), so they can't drift. They run on every exchange, whichever side
made the offer: today they're written to check SIPSorcery's answers and re-offers, and most of
them apply to the far end's as well (an answer with a different number of m-lines, a rejected
BUNDLE tag, a payload type that changes meaning within a session). A mark says the S-number if
it's one of the refactor plan's, the clause, and the line, as the transcripts do.

### 3.7 Controls

The live modes have buttons for what makes renegotiation interesting. On SIPSorcery's side:

- add or remove a track (audio, video, text, a data channel), set a stream's direction (hold,
  resume, `inactive`), set codec preferences, restart ICE;
- create an offer and choose when to send it (to make glare), roll back (WebRTC), re-INVITE
  without SDP (offer in the 200, answer in the ACK), UPDATE;
- **edit before sending**: change our SDP by hand before it goes, for interop experiments. It's
  marked in the trace as edited, and the standards checks run on what was sent.

On a browser's side, through the peer page: `addTransceiver`, `setDirection`, `stop`,
`setCodecPreferences`, `replaceTrack(null)`, `createDataChannel`, `restartIce`,
`setParameters`. A SIP endpoint does whatever it does; the inspector records it.

### 3.8 Export

- Copy either side's SDP, raw or normalised.
- Save the trace (redacted by default).
- **Markdown for an issue**: the exchanges, the grid as a table, the marks and mismatches.
- **A golden test**: for the offline, loopback and SIP modes, where our profile is known, a
  `SdpCorpus` entry for each remote SDP and a test method that replays the sequence. The
  transcript it produces is what the inspector showed.

### 3.9 Media, second

Enough to show that the agreed state is real, and no more:

- audio: a level meter each way, from the decoded audio where the CLI has the codec, otherwise
  from the audio level header extension if it was agreed;
- video: a thumbnail each way, a few frames a second, decoded with what the CLI has (the VP8 and
  VP9 ports; H.264 through FFmpeg if it's installed), otherwise frames and key frames counted;
- data channels: messages and bytes each way;
- a sparkline of packets per second each way on every row.

No playout device unless asked (`--audio play`, as `sip call` does).

### 3.10 The four lanes

```
 Our SDP ✓ Valid   Explain Edit │ Our streams     Explain both     Their streams │ Their SDP ✓ Valid   Explain Edit
┌───────────────────────────────┐ ┌──────────┐                     ┌──────────┐ ┌───────────────────────────────┐
│ v=0                           │ │ Audio    │ ◀━━━━━━ opus ━━━━━▶ │ Audio    │ │ v=0                           │
│ m=audio 56900 … 111 0 101     │ │ sendrecv │                     │ sendrecv │ │ m=audio 9 … 111 0 101         │
│ a=sendrecv                    │ ├──────────┤                     ├──────────┤ │ a=sendrecv                    │
│ m=video …                     │ │ Video    │ ◀━━━━━━ VP8         │ Video    │ │ m=video …                     │
│ a=recvonly                    │ │ recvonly │                     │ sendonly │ │ a=sendonly                    │
│                               │ └──────────┘                     └──────────┘ │                               │
│                               │ ┌ No problems ──────────────────────────────┐ │                               │
└───────────────────────────────┘ └───────────────────────────────────────────┘ └───────────────────────────────┘
        ‹ ①──②──③──④ ›                           Linked                               ‹ ①──②──③──④ ›
```

One question on one screen: what did these two SDPs do to the streams? It was worked out with mock-ups
on 22 December 2026, to start from less and add to it one thing at a time.

- **An SDP a side, on the outside, and its streams beside it.** The arrow between a pair of streams is
  which way the media goes and the format sent, from the library's snapshot after the exchange, not
  from the page's reading of the texts. A stream that's closed or wasn't agreed has a cross.
- **A timeline a side** steps through that side's own SDPs. **Linked**, a step is one description of the
  trace: the offer, when the arrows go and it waits for its answer, and then the answer. Unlinked, a side
  goes by itself, and the arrows are gone until **Apply**.
- **Edit** is off until it's asked for, and locks that side's timeline until **Reset**, so an edit is
  never mixed up with the recording. The mark by each title is whether the text is valid as an SDP,
  checked in the page (`sdptext.js`) as it's typed.
- **Apply** shows the trace's own outcome when the two SDPs are an exchange in it. Any other pair is
  POSTed to `/negotiate`, and `SdpWhatIf` answers with SIPSorcery's word: it makes a session with our
  SDP's streams (formats and directions), has it make the offer or take theirs, sets their answer, and
  runs the standards checks on the two texts. It never touches a lab's live sessions. What it can't
  know from two SDPs is what came before them: the ports, ICE and keys are its own, and a stream the
  history had closed is closed again by an exchange of its own first.
- **The box** over Link has a refusal and its reason, and the standards checks' marks. Red is for one that
  failed, or that was agreed and can't carry media, and yellow for a departure that SIPSorcery took. When
  removing the browser's first stream has ended the call, it says so: the browser makes another connection for
  the rest and its SDP doesn't say it has, so all the trace had was the next offer's `WrongSignalingState`.
- **The packets** (step 6), in a lab: each half of an arrow is solid while its packets are going, hollow while
  there are none, and red while they weren't agreed or are no use, with a few words under it. The box has what's
  wrong with them before the standards' marks, and says "the packets match" when nothing is. Step back, and it's
  what they did after that exchange. Two SDPs that weren't exchanged, and a trace with no counts in it (one from
  the softphone, say), look as they did. Nothing else was added to the page.
- **Explain**, on demand, puts an SDP in plain English (`explain.js`), with what's easy to miss first:
  header extensions, limits in an `fmtp`, a feedback line that isn't there. It's a summary in place of the
  SDP or notes between its lines, and *Explain both* has the two sides in one table.
- **In a lab** the controls are a strip over the lanes, and the page follows the trace from its end; step
  back and it stays where it is. The lab's log is in Details.

Files: `lanes.js` is what the page shows, with no drawing in it (410 lines), `lanespage.js` draws it
(361), `sdptext.js` reads one SDP (115), `packets.js` puts the packets on an arrow and in the box (39),
`explain.js` is Explain (137), and `SdpWhatIf.cs` is 229.

Building it found three things:

- **A SIP trace had SIPSorcery's rewrite of what it received.** `RTPSession.SetRemoteDescription` takes a
  parsed `SDP`, so the record had `SDP.ToString()`, which can leave out what it didn't understand. The
  record now has the text the `SDP` was parsed from, unless the application has changed it since.
- **Two standards checks were missing**, both on an answer: a direction that doesn't fit the offer's (RFC
  3264 section 6.1), and an `a=setup` that leaves nobody to start DTLS (RFC 5763 section 5, RFC 4145
  section 4.1).
- **A format with an `a=rtpmap` that isn't on its `m=` line counts as offered**, by design
  (`ApplyParsedFormatOrder`), so taking a payload type off the `m=` line in an edit isn't enough to
  withdraw it. Not changed.

Testing: Node tests for the four modules with no drawing, one of which checks that the SDPs of the
golden corpus are all valid but the ones made not to be; `SdpWhatIfTests`; and `SdpLabTests` steps the
lanes, and edits an answer, in each browser.

## 4. Library changes

All new types go in a new folder, `src/SIPSorcery/net/SDP/Diagnostics/`. They hold only values
(strings, numbers, enums, lists of those), never a live object, so holding one keeps nothing
alive, it can't change under the reader, and System.Text.Json writes it as it is. The library
has no JSON dependency (it targets netstandard2.0 up) and doesn't gain one.

### 4.1 A snapshot of the streams (step 0)

```csharp
public sealed class MediaSessionSnapshot
{
    public bool IsWebRtc { get; }
    public ulong? RemoteDescriptionVersion { get; }
    public bool RequireRenegotiation { get; }
    public string SignalingState { get; }           // a peer connection's, else null
    public string BundleGroup { get; }              // as the current descriptions have it
    public string DtlsRole { get; }                 // client, server, or null
    public bool? IsDtlsComplete { get; }
    public IReadOnlyList<MediaStreamSnapshot> Streams { get; }   // audio, video, text in m-line order
    public IReadOnlyList<DataChannelSnapshot> DataChannels { get; }
}

public sealed class MediaStreamSnapshot
{
    public SDPMediaTypesEnum Kind { get; }
    public int Index { get; }                       // among its kind
    public string Mid { get; }
    public MediaStreamStatusEnum? LocalStatus { get; }
    public MediaStreamStatusEnum? RemoteStatus { get; }
    public MediaStreamStatusEnum? LocalStatusBeforeAnswer { get; }
    public bool Rejected { get; }                   // port 0 either way
    public IReadOnlyList<FormatSnapshot> Agreed { get; }         // ID, rtpmap, our fmtp, their fmtp, rtcp-fb
    public FormatSnapshot Sending { get; }          // null when there's none, never throws
    public int? TelephoneEventSend { get; }
    public int? TelephoneEventOffered { get; }
    public IReadOnlyList<HeaderExtensionSnapshot> HeaderExtensions { get; }
    public IReadOnlyList<string> UnknownRemoteExtmap { get; }    // the a=extmap lines the parser keeps as extra attributes
    public uint LocalSsrc { get; }
    public string Cname { get; }
    public uint RemoteSsrc { get; }                 // learnt from packets, 0 if none yet
    public IReadOnlyList<uint> RemoteSdpSsrcs { get; }
    public string Destination { get; }
    public string ControlDestination { get; }
    public int LocalRtpPort { get; }
    public string Security { get; }                 // plain, plain-agreed, sdes:<suite>, dtls-srtp, waiting-for-keys
    public FecSnapshot Fec { get; }                 // RED, ULPFEC, media payload types, or null
    public bool IsRtcpOpen { get; }
    public IReadOnlyList<FormatSnapshot> CodecPreferences { get; }
}

public sealed class HeaderExtensionSnapshot
{
    public string Uri { get; }
    public int? OurId { get; }                      // in our last description
    public int? TheirId { get; }                    // in theirs
    public int? SendId { get; }                     // what we write, if we write it
    public bool Writes { get; }                     // the library writes it on every packet
    public bool Reads { get; }                      // the library reads it from packets it receives
}
```

The names are a sketch. `RTPSession.GetMediaSnapshot()` returns one, built by an internal
`MediaSessionSnapshotBuilder` that reads the internal members directly; `RTCPeerConnection`
overrides it to add the session-level part and the data channels. The sending format is worked
out by a new internal `TryGetSendingFormat()` that doesn't throw and creates nothing.

**As built** (step 0). The types are in `net/SDP/Diagnostics/MediaSessionSnapshot.cs`, the builder
beside them, and what only a stream can see in a new partial, `MediaStream.Snapshot.cs`. Where it
differs from the sketch:

- A peer connection's part is a `PeerConnectionSnapshot` (signalling state, the four descriptions'
  types, ICE and connection states, `IsDtlsClient`, DTLS complete, SCTP state and max message
  size, the data channels), null for a plain `RTPSession`. So no `IsWebRtc`, and the builder reads
  the peer connection itself rather than `RTCPeerConnection` overriding the method.
- No `BundleGroup`: it's in the SDP, which the inspector has. No `LocalRtpPort` yet.
- A header extension has `RemoteId`, `LocalTrackId`, `SendId` and `IsSentNow`, not `OurId`,
  `Writes` and `Reads`. A plain `RTPSession` doesn't keep its last local description, and the IDs
  of the MID and transport-wide sequence number in our SDP aren't kept per stream, so our IDs are
  read from our SDP; the snapshot says what the stream does. Every extension with a `RemoteId` is
  read from packets, so there's no `Reads`. The MID's `IsSentNow` turns false once a receiver
  report covers our SSRC.
- `Security` is an enum (plain, plain agreed by best-effort SDES, SRTP, waiting for keys); how the
  keys are exchanged is the session's `SecureMediaOption`. The CNAME is the session's.
- Added: each stream's `RemoteMLineIndex` (the session matches the n-th stream of a kind to the
  n-th m-line of that kind), `IsNackAgreed` and `CanRequestKeyFrame`, and `RemoteSsrc` is null
  until a packet arrives. A stream with neither a local nor a remote track (a peer connection's
  primary audio stream before it has one) isn't listed.
- The golden transcripts print a `remote m-line:` line as well as the `extension` and `ssrc:` lines.

### 4.2 A record per description (step 1)

```csharp
public sealed class SdpDescriptionRecord
{
    public DateTime At { get; }
    public bool IsLocal { get; }
    public string Type { get; }                     // offer, answer, pranswer, rollback
    public string Sdp { get; }
    public SetDescriptionResultEnum Result { get; }
    public string FailureReason { get; }
    public IReadOnlyList<SdpMediaDecision> Media { get; }       // a remote description's, per m-line
    public IReadOnlyList<int> Omitted { get; }      // our streams a remote answer left out
    public MediaSessionSnapshot After { get; }
}

public sealed class SdpMediaDecision
{
    public int MLineIndex { get; }
    public SDPMediaTypesEnum Kind { get; }
    public int StreamIndex { get; }
    public string Mid { get; }
    public SdpMediaOutcome Outcome { get; }         // Accepted, Declined, Rejected, NewStream, PlaceholderTrack
    public SetDescriptionResultEnum RejectReason { get; }
    public MediaStreamStatusEnum LocalStatus { get; }
    public MediaStreamStatusEnum RemoteStatus { get; }
    public MediaStreamStatusEnum? LocalStatusBeforeAnswer { get; }
    public IReadOnlyList<FormatSnapshot> LocalFormats { get; }
    public IReadOnlyList<FormatSnapshot> RemoteFormats { get; }
    public int? TelephoneEventSend { get; }
    public FecSnapshot Fec { get; }
    public string Crypto { get; }                   // unchanged, plain, srtp:<suite>; keys complete or not
    public bool ClosesRtcp { get; }
    public bool IsRtcpMuxAgreed { get; }
    public string Destination { get; }             // null when unchanged
}
```

`SdpMediaDecision` is a public copy of the internal `SdpMediaNegotiation`, made by an internal
mapper (~120 lines) next to it, so a field added to one shows up as missing in the other's tests.
A local description has no decisions: its record says what it changed, from the snapshots
before and after, and for an offer the header extension IDs the builder picked.

`RTPSession` gains one event:

```csharp
public event Action<SdpDescriptionRecord> OnDescriptionSet;
```

It's raised once each time a description is set, local or remote, whether it succeeded or
failed, as the last thing the call does. For `RTCPeerConnection` that means at the end of its own
`setLocalDescription` and `setRemoteDescription`, after `ontrack` and `onsignalingstatechange`,
which fixes the early-snapshot problem in [2.4](#24-the-library) for anyone who uses it instead
of `OnRemoteDescriptionChanged`. An exception from a handler is logged and doesn't change the
result. Building the record costs a snapshot, so it's only built when the event has a handler.

Changes outside negotiation (a track added, a direction set, a remote SSRC learnt, the SRTP keys
in) raise nothing: the inspector polls `GetMediaSnapshot()` once a second and diffs
([open question 2](#9-open-questions)).

**As built** (step 1). The types are in `net/SDP/Diagnostics/SdpDescriptionRecord.cs`, and an
internal `SdpDescriptionRecorder` beside them raises the event, so `RTPSession` only declares it
and forwards to it. Every way of setting a description goes through the recorder once: the public
setters of both classes, and the internal ones the SIP user agent uses (a provisional answer, its
confirmation, and the rollback of a failed re-INVITE's offer). What they call to do the work
doesn't, so a peer connection's description is recorded once, when its own setter ends. Where it
differs from the sketch:

- The record has `Before` as well as `After`: the plan's prose says a local description's record
  shows what it changed from the snapshots before and after. A failure's two are the same.
- `Sequence` numbers every description set on the session, recorded or not. A description set by a
  handler of an event the call raises (an answer set when the remote offer's event comes, say) has
  its own record, raised first since its call ends first, so the number keeps the order the calls
  were made in. `At` is when the call began; on .NET Framework the clock can move in steps of about
  15 ms.
- `Type` is `RTCSdpType`, not a string. A plain `RTPSession`'s records are offers and answers.
- `FailureReason` is given where there's more to say than the result: the negotiator's reason,
  how an answer differs from our offer, the part of the SDP that couldn't be read, the signalling
  state a description wasn't allowed in. Null for a failure the result says all of, such as a
  missing DTLS fingerprint.
- A decision's `Outcome` is accepted, declined or rejected; a new stream and a placeholder track
  are flags beside it (`IsNewStream`, `CreatesPlaceholderTrack`), as either can go with any
  outcome. `RejectReason` is null unless rejected.
- A decision has `LocalFormats` (as in the snapshot, each with the remote fmtp) and
  `RemotePayloadTypes`, the remote party's order, rather than a second list of formats whose
  fields would mean something else.
- `Crypto` is an `SdpCryptoDecision` (best-effort SDES's choice, secure profile, keys taken, keys
  complete, the suite), null when SDES doesn't touch the stream. It never has keys. `Sdp` does have
  whatever the SDP has, keys included, and says so.
- Omitted streams are `SdpOmittedStream` (kind and index), not plain indexes.
- An exception from a handler isn't caught: it's thrown from the call that set the description,
  which is set by then, so the application sees it rather than a log line. The plan had it logged.
  The golden transcripts print each m-line's
  decision and any failure reason under `result:`, and the harness checks each description set
  raises exactly one record that agrees with the call, raised after a peer connection's signalling
  state changes, with snapshots that match the session's before and after.

### 4.3 Counters (step 6)

`MediaStream.GetCounters()` returns a copy, an `RtpStreamCounters`, marked `SIPSORCERY002` as the
snapshot and the record are:

```csharp
public sealed class RtpStreamCounters
{
    public DateTime Since { get; }                                          // when the counting started
    public long PacketsIn { get; }                                          // and PacketsOut, BytesIn, BytesOut
    public IReadOnlyDictionary<int, long> PacketsInByPayloadType { get; }   // and PacketsOutByPayloadType
    public IReadOnlyDictionary<int, long> ExtensionIdsIn { get; }           // and ExtensionIdsOut
    public IReadOnlyList<uint> SsrcsIn { get; }                             // the last eight new ones
    public long UnknownPayloadTypeIn { get; }                               // dropped, in PacketsIn
    public long UndecryptedWithoutKeys { get; }                             // dropped, not in PacketsIn
    public long UndecryptedWithKeys { get; }                                // dropped, not in PacketsIn
    public DateTime? LastIn { get; }                                        // and LastOut
}
```

They have to be in the library: no event is raised for a packet sent, and `OnRtpPacketReceived` is
raised only for packets the session keeps.

- **Off until asked.** The first `GetCounters()` starts the counting and returns zeros. Until then a
  packet costs a check for null, and a stream none of the 6 KB of counts, which matters to a server with
  thousands of streams that nobody will inspect.
- **On the wire.** What's counted is each packet as it's handed to the transport or arrives: RED and
  ULPFEC under their own payload types, padding, RTP events, and packets sent again for a NACK. RTCP isn't.
  SRTP leaves the header in the clear, so a packet sent is read from the bytes that go out, in the two places
  that hand them to the transport.
- **What's dropped**, from reading the receive path. A stream drops a packet it can't decrypt, with or
  without keys to try, and one whose payload type it has no format for. The sketch's "wrong SSRC" isn't
  a drop: a stream takes packets from any SSRC the session routes to it, so `SsrcsIn` is where a second one shows.
  A packet that can't be decrypted is only counted. Its payload type, extensions and SSRC aren't, as
  anyone could have sent it.
- **Not counted.** A packet the session can't match to a stream, by SSRC, MID, payload type or port, has
  no stream to be counted on; it's logged, as before. Nor are the packets that the session throws away
  while it waits for keys, if there are too many or they're too old, or those that a stream's jitter
  buffer or FEC leaves out.
- **Differences from the sketch.** Dictionaries of what was seen, not lists of 128 and 256 that are nearly
  all zeros, since a trace writes them once a second. Three drop counts in place of `DroppedIn`, because the rule
  about SRTP failures has to leave out those before the keys were in. `Since`, because the counts start late.

`RtpPacketCounter` (204 lines) does the counting, with `Interlocked` and no lock (one only for a change of
SSRC), and allocates nothing for a packet. `MediaStream.Counters.cs` (42) has the method, and
`MediaStream.cs` seven one-line calls. `RTPHeader.GetHeaderExtensions` and the counter read the elements with
the same code, `TryReadExtensionElement`, which was the loop in the first.

**What it costs.** `benchmarks/SIPSorcery/RtpBenchmarks`, a packet at a time on a Core i9-10900 with .NET 10,
with no SRTP and, but for the third row, no network, so the counting is as large a part as it can be:

| A packet | Not counting | Counting | |
|---|---|---|---|
| Audio sent, with an audio level | 83 ns | 122 ns | +39 ns |
| Video sent | 94 ns | 125 ns | +31 ns |
| Audio sent on a real socket | 3,171 ns | 3,223 ns | +1.6% |
| Audio received, with an audio level | 104 ns | 144 ns | +40 ns |
| Video received | 144 ns | 170 ns | +26 ns |

What's allocated is the same either way. Against master, a stream that isn't counting sends in the same
time and takes 1 to 7 ns more to receive a packet, over two runs of each.

### 4.4 Lines per class

| Class | Now | After | Steps | Note |
|---|---|---|---|---|
| `RTPSession` | 4,245 | ~4,285 | 0, 1 | **Flag.** Already over. Only `GetMediaSnapshot`, raising the event, and the call sites |
| `RTCPeerConnection` | 3,114 | ~3,160 | 0, 1 | **Flag.** Already over. The override and raising the event at the end of its two setters |
| `MediaStream` (`MediaStream.cs`) | 2,406 | ~2,430 | 0, 6 | `TryGetSendingFormat` and the counter calls; the counters themselves in a new partial. As built: 2,581 before step 6 and 2,591 after, the growth to 2,581 being other work |
| `AudioStream`, `VideoStream` | — | +~10 each | 0 | their sending format without side effects |
| `SdpNegotiationResult` | 216 | 216 | 1 | unchanged; the mapper is a new file |
| New: snapshot types, builder | — | ~350, ~250 | 0 | |
| New: record types, mapper | — | ~250, ~120 | 1 | |
| New: `RtpStreamCounters`, `RtpPacketCounter` | — | 98, 204 | 6 | as built |
| New, in the CLI: `SdpPacketWatch`, `SdpBrowserView`, `SdpLabMedia` | — | 436, 94, 348 | 6 | as built; `SdpLab` is 497 with the calls to them |
| `SdpGolden` (tests) | 802 | 76 | 0, 2 | the snapshot prints from the new type; the checks, printer and runner move to the CLI (step 2's as-built) |

## 5. Where it lives

| Option | For | Against | |
|---|---|---|---|
| **An `sdp` noun on the `sipsorcery` CLI** | installs with `dotnet tool install`; has the local page and WHIP plumbing (`webrtc browser-test`), the codecs, `--json` and exit codes; `sdp explain` fits the other diagnostics verbs | net10.0 only (fine for a tool) | **chosen** |
| A tab in the softphone | users already have it | call first and SIP only; it ships to the app stores, which is the wrong place for a lab | no, but it writes traces (step 7) |
| An example under `examples/` | easy to read | examples are for reading, not installing; nothing shares the plumbing | no |
| A desktop app | — | a localhost page works on every platform | no |

The page is plain ES modules and CSS with no build step, as the softphone's desktop page is,
embedded in the CLI as resources. Its likely size, from the softphone's: about 1,500 lines of
JS split by panel (exchanges, grid, detail tabs, controls, peer), each module under 400.

CLI layout: `src/SIPSorcery.Cli/Commands/sdp/` with `SdpExplainCommand`, `SdpViewCommand`,
`SdpLabCommand`, the profiles, the trace writer and reader, the redactor, and `wwwroot/`.

## 6. Steps

Each step is one PR. Steps 0 and 1 are in the library and change no behaviour; the rest are in
the CLI, apart from step 6's counters and step 7's softphone change.

| Step | What | Size | Behaviour change |
|---|---|---|---|
| 0 | Public stream snapshot; the golden harness prints it | M | new API; transcripts gain extension and SSRC lines |
| 1 | Public record per description set | M | new API, new event |
| 2 | Shared standards checks; `sdp explain` offline | M | new CLI verb |
| 3 | Trace format, writer, redactor; `sdp view` and the page, read only | L | new CLI verb |
| 4 | `sdp lab`: loopback and SIP, with controls | L | — |
| 5 | Browser and WHIP modes; the peer page and the *peer says* layer | M | — |
| 6 | Observed layer: per-stream counters, mismatch rules | M | counters in the receive and send paths |
| 7 | Export: Markdown, golden test; the softphone saves traces | M | softphone: a Save trace button |
| 8 | Media previews | S | — |

**Step 0 – a public stream snapshot.** The types and builder of [4.1](#41-a-snapshot-of-the-streams-step-0),
`GetMediaSnapshot()`, and the side-effect-free sending format. `SdpGolden.Snapshot` prints from
the new type: the same lines as now, plus `extensions:` and `ssrc:` lines (SSRCs and CNAMEs are
random, so the `ssrc:` line says which are set and whether they match the SDP, as
`NormaliseSdp` hides them in the SDP). The transcripts are
regenerated, and the review checks that only the new lines differ. That pins the snapshot
against 96 transcripts before anything depends on it.

**Step 1 – a record per description.** The types, mapper and event of [4.2](#42-a-record-per-description-step-1).
The golden harness subscribes to `OnDescriptionSet` and prints each m-line's decision under
`result:`, so the transcripts test the record, and a peer connection's record is checked to
come after its signalling state change.

**Step 2 – shared checks, and `sdp explain`.** The check functions move out of `SdpGolden.cs`
into `src/SIPSorcery.Cli/Commands/sdp/Checks/` and the unit tests compile them from there as a
linked file ([open question 3](#9-open-questions)). Checks written for our answers are made to
run on whichever side answered. Then the CLI side, about 800 lines: the profiles, the offline
runner (real sessions, as the golden tests make them), the transcript printer in the golden
format, and `--json`.

```
sipsorcery sdp explain offer.sdp --profile sip-audio
sipsorcery sdp explain offer.sdp reoffer.sdp --profile webrtc-av --json
sipsorcery sdp explain --profile my-session.json < issue-2112.txt
```

**As built** (step 2). Where it differs from the above:

- **More than the checks moved.** The checks, the transcript printer and the session runner (the
  part of the golden harness that sets descriptions and writes the transcript) are all the CLI's, in
  `src/SIPSorcery.Cli/Commands/sdp/Shared/` (namespace `SIPSorcery.Cli.Commands.Sdp`), and the unit
  tests compile the folder as linked files. So `sdp explain` can't drift from the goldens: what the
  golden harness adds is its assertions, as a subclass (`SdpGoldenSession`, 105 lines) that overrides
  the runner's two hooks. `SdpGolden.cs` is down from 936 lines to 76; the shared files are
  `SdpChecks` 617, `SdpSessionRunner` 563, `SdpTranscript` 407 and `SdpNormaliser` 243 (moved from the
  test helpers). The CLI's own are `SdpExplainCommand` 337, `SdpProfile` 359 and `SdpProfilesCommand` 75.
- **The far end's SDP is checked too.** The answer checks (RFC 3264 section 6, RFC 9429's mids, RFC
  4733's telephone events), the re-offer checks (RFC 3264 section 8, the RTX pairs) and the payload
  type tracker (S13) run on their answers and re-offers as on ours, and their marks say `theirs`
  where ours say the conflict's number or `new`. The checks that are about whether we accepted a
  description (S1, S3, S10, S11, the fingerprints) and the H.264 packetization check stay ours only.
  A SIP answer with no `a=mid` at all isn't marked: RFC 5888 section 9.2 lets an answerer that
  doesn't do grouping leave them out. Three golden transcripts gained a `theirs` mark, all real:
  `Sip.Sequence.OpusOurOfferThenTheirAnswer` (their telephone-event first in an Opus answer),
  `Sip.Sequence.OurOfferAnswerLeavesOutVideo` (an answer with fewer m= lines than the offer) and
  `Sip.Sequence.OurOfferThenTheirReoffer` (a re-offer that drops a stream).
- **Profiles are data**, the JSON a profile file has, and the presets are the golden tests'
  sessions (`sip-av`, `webrtc-video-levels` and so on) plus `webrtc-audio` and `webrtc-data`.
  `sipsorcery sdp profiles` lists them, or prints one as JSON to start a file from. Codec
  preferences (`setCodecPreferences`) aren't in profiles yet. Without `--profile` the first SDP
  picks one: `webrtc-av` with DTLS, `sip-av` without, noted on stderr.
- **Sessions bind to loopback**, so explaining an SDP opens no port a firewall asks about. The
  goldens' sessions bind to any address; the transcripts are the same, as addresses are normalised.
- **`--we-offer`**: our offer first, and the first SDP is their answer to it. A text can hold a
  sequence: it's split at each `v=0` line, and what comes before the first (a SIP message's
  headers) is left out with a note.
- **Exit codes**: 0 for every description accepted with no mark, 1 for one refused or a mark, 2 for
  bad arguments. `--json` writes the result with enums by name: the profile, the session, whether
  all was accepted, the count of marks, and each step with its result, decisions, snapshot, SDP and
  marks.
- **Testing.** `test/SIPSorcery.Cli.UnitTest` links the corpus and the expected transcripts: each of
  the 61 corpus SDPs gives its golden transcript, all but the title, and a test fails when a new
  corpus golden isn't in the list. A sequence of three offers and `--we-offer` give the golden
  sequences' steps. The redaction tests are step 3's, with the redactor.

**Step 3 – traces, and the page.** The trace writer, reader and redactor (~450 lines), `sdp
view` serving the page (~150), and the page read only: exchanges, the grid, and the detail tabs
(~1,000 lines of JS and CSS). The SDP diff comes from the softphone's `streams.js` (`keyed`,
`sdpHtml`, `wasText`), moved into a module both can load. `sdp explain --open` shows its result
in the page.

**As built** (step 3). Where it differs from the above:

- **The trace** is JSON lines: a `header` (`format` `sipsorcery-sdp-trace`, `version` 1, `tool`,
  `library`, `at`, `redacted`, `ours` with the session type and the profile as JSON, and `theirs`
  with a name), then `description` (the library's `SdpDescriptionRecord` without its before and
  after, plus the step's `label`, its `source` file and its `marks`), `snapshot` (`cause` `start`,
  `description` or `state`, with the description's `sequence`, and the `MediaSessionSnapshot`) and
  `note` events. `observed`, `peer` and `transport` events, and a description's SIP message, come
  with the steps that have them. The reader takes any version up to its own and keeps events it
  doesn't know. Writer 247 lines, reader 120, redactor 246.
- **Redaction** is by default; `--unredacted` leaves the trace as it was. Addresses become
  192.0.2.N, then 198.51.100.N and 203.0.113.N, and IPv6 ones `2001:db8::N`, the same stand-in for
  the same address through the trace (the unspecified and loopback addresses stay). An `ice-ufrag`
  becomes `ufragN` (a candidate's too), an `ice-pwd` `redactedpasswordNNNNNNNN`, a fingerprint
  zero bytes with a count at the end, an SDES key zero bytes of the same length with a count, a
  CNAME `cnameN`, a named o= user `userN`, a SIP URI's user part goes, and `e=`, `p=`, `u=` and `k=`
  lines say `redacted`. Each keeps its shape, so a redacted SDP still parses and explains as the
  original did: the tests check that.
- **`sdp view <trace>`** serves the page on `http://localhost:8090/` (`--port`), from files
  embedded in the CLI, with the trace at `/trace.jsonl`, and opens a browser (`--no-open` not to);
  `HttpListener`, GET only, a `default-src 'self'` content security policy, and nothing but the
  page's own files. The page can also open a trace file, or take one dropped on it, so it works
  saved. `sdp explain` gained `--trace <file>`, `--open` (serve its trace in the page until Ctrl+C),
  `--port` and `--unredacted`. `SdpViewCommand` 143 lines, `SdpViewServer` 205; `SdpExplainCommand`
  went from 337 to 430. Explaining now logs only errors (`-v` for all): closing a SIP session sends
  an RTCP BYE that a loopback socket can't, and the warning was noise.
- **The SDP diff** is `sdpdiff.js` in the softphone's `desktop/wwwroot`, which all three softphone
  builds take whole, and the CLI embeds it from there. `lineKey`, `keyed`, `sdpHtml` and `wasText`
  moved unchanged from `streams.js` (631 lines to 576); `sections()` is new, to diff one m-line
  against the same m-line before.
- **The page** is `index.html` 59 lines, `styles.css` 154, `model.js` 266 (no DOM, so Node tests
  it) and `inspector.js` 415. Exchanges group the descriptions: an offer starts one, the other
  side's provisional and final answers join it, a rollback or a refused offer closes it, and an
  answer with no offer open is one of its own. The grid has a row per stream (kind and index, as
  the library numbers them, ordered by m-line) and one for the data channels. A cell is the
  stream after the exchange: ⇄, →, ← or ◦ from the two directions, ✕ rejected, … our offer not
  answered yet, – our track in no m-line of the negotiation; the format sent; a dot when the
  directions, the format sent, the agreed formats or the telephone-event type changed; and badges
  from the library's decision (declined, placeholder track, rejected). The detail has **State**
  (the agreed layer, the session's and the peer connection's state), **SDP** (the stream's m-line
  in the offer and the answer, each against the same side's previous SDP, the session lines and
  the other m-lines folded), **Decision** (the library's record) and **Extensions** (each side's
  extmap IDs, and what the library sends and reads). The observed and peer layers, and Rx/Tx, wait
  for steps 5 and 6; the marks are those `sdp explain` found.
- **Testing.** `SdpTraceTests` (506 lines): for eight SDPs (WebRTC, SDES, SIP, and our offer with
  their answer), the addresses, ICE credentials, fingerprints, keys and CNAMEs of the unredacted
  trace, found by the SDPs' structure and not the redactor's patterns, appear nowhere in the
  redacted one, and the redacted SDPs explain as the originals did; the corpus's addresses are
  moved out of the documentation ranges first, as those are the stand-ins. Then one stand-in per
  address through a hold and resume, the events' order, the reader's errors, `--trace`, and the
  server (the page's files, the trace, 404, 405). `SdpPageTests` runs 26 Node tests
  (`test/SIPSorcery.Cli.UnitTest/SdpPage/*.test.mjs`) on the files the CLI embeds, with traces it
  writes first, and passes with a note where Node isn't installed. The `test/browser` smoke test
  is step 5's, as section 7 has it; this step's page was checked by hand in a browser with a hold
  and resume, Safari's offer with a data channel, Chrome's answer to our offer and a refused offer.

**Step 4 – `sdp lab`: loopback and SIP.** A session host that owns one or two sessions and
writes the trace as it goes (~300), the controls over a WebSocket (~200), the SIP mode on
`SIPUserAgent` with hold, resume, add and remove, re-INVITE without SDP and UPDATE (~350),
loopback (~150), and the page's controls panel and live updates (~400 JS).

```
sipsorcery sdp lab --loopback --profile webrtc-av --peer-profile webrtc-audio
sipsorcery sdp lab --sip 1000@pbx.example.com --profile sip-av
sipsorcery sdp lab --sip --listen 5080 --profile sip-audio-sdes
```

**As built** (step 4). Where it differs from the above:

- **The shape.** `SdpLab` (324 lines) has our session, made from a profile, and writes the trace
  as descriptions are set, whatever sets them: it takes the session's `OnDescriptionSet` and gives
  each record to the runner's new `Observe`, so a description the lab or a SIP user agent set gets
  the same step and the same checks as one `sdp explain` set. `SdpSessionRunner` went from 574 to
  669 lines: `Remote` was split into `RemoteSet`, `LocalOfferSet` and `LocalAnswerSet`, which both
  paths use, and the golden transcripts are unchanged (736 SDP tests on net10.0, 735 on net472).
  The trace writer's loop over a run's steps became `WriteStep`, so `sdp explain` and `sdp lab`
  write the same events; it gained a `peer` event and a note's `sdp` (247 to 274 lines).
  `SdpLabLog` (148) keeps the lines for the page and appends them to `--trace`'s file, redacted by
  default for both. `SdpLoopbackLab` 521, `SdpSipLab` 318, `SdpLabCommand` 324.
- **Server-sent events and POST, not a WebSocket.** The page needs a stream of the trace's lines
  and the lab's state one way, and an action now and then the other. `GET /lab/events` is
  server-sent events: a line per event with its number as the ID, and an `event: lab` with the
  state when it changes. A browser reconnects by itself and sends `Last-Event-ID`, so the stream
  picks up where it was. `GET /lab` is the state, `POST /lab` an action as JSON, answered with the
  state after it, and `/trace.jsonl` the trace so far. An answer can arrive after a newer state that
  was pushed, so a state has a `version`, which goes up when it changes, and the page doesn't show
  one that's older than the newest it's had. A POST must have the page's `Origin`
  (`http://localhost:<port>`) and `Content-Type: application/json`, which a form on a page
  elsewhere can't send, and be 256 KB at most. `SdpViewServer` went from 205 to 390 lines.
- **Loopback** runs our session against another made from `--peer-profile`, of the same kind, and
  the lab passes the SDP between them. Either side can offer; hold and resume (RFC 3264 section
  8.4: sendrecv to sendonly and recvonly to inactive, and back), set a kind's direction, put a
  codec first (`setCodecPreferences`), add or remove a track, restart ICE, add a data channel, and
  roll back an offer (WebRTC). **Hold before sending** keeps each offer and answer once it's set,
  to be edited, sent when chosen, or crossed with the other side's for glare. An edited SDP goes
  in the trace as a note with the SDP as sent; for one of ours, the note has the checks on what was
  sent (it parses, its fingerprints, and an answer against their offer), as the runner's are on
  what our session set. A WebRTC side that gets an offer while its own waits rolls its own back,
  as W3C WebRTC's `setRemoteDescription` has it (the library does), and the trace says so. The
  other session's streams go in as `peer` events when they change, and the page shows them under
  *Their session* in State.
- **SIP** calls with `--sip <uri>` or waits for a call with `--sip`, on `--listen`'s port (5060 by
  default, UDP and TCP; one call, and a second gets 486). The profile must be a sip one, and our
  session binds beyond loopback (`SdpProfile.CreateSession(bindToLoopback: false)`).
  `SIPUserAgent` sets the descriptions; the lab's `OnDescriptionSet` handler takes a lock and
  catches what it throws, as an exception there would go to the user agent. Their descriptions'
  source is the SIP message that carried the SDP (the transport's trace events), and a note says
  which message ours went in. The controls are the user agent's: hold, resume, a re-INVITE, add or
  remove video (when the profile has it), a direction for the next offer, and hang up. Their INVITE
  or re-INVITE without an offer, and an UPDATE, get a note.
- **Not done: re-INVITE without SDP, and UPDATE.** `SIPUserAgent` can't send either:
  `SendReInviteRequest` always has an offer, and there's no UPDATE (RFC 3311) either way. Both
  belong in the user agent (3,078 lines), so they're a follow-up of their own. Two more gaps
  found: `OnCallHungup` says it's for a hang-up by the far end, and it's raised for our `Hangup()`
  too (the lab keeps a flag); and with no direction on `RTCRtpTransceiver` (2.4), a direction is
  set on the first stream of a kind (`SetMediaStreamStatus`), so a second audio stream can't be
  held on its own.
  *Since done in the user agent:* `SendReInviteWithoutOffer`, `SendUpdate` and answering both, in
  `SIPSessionModifier`, and `OnCallHungup`'s doc says it's raised for either end's hang-up. The lab's
  controls for them are still to come.
- **The page.** `lab.js` (178 lines) connects when `/lab` answers, takes the lines and the state
  from an `EventSource` (batched on a timer, not a frame: a tab that isn't showing has none), draws
  the controls from the state's list of what can be done now, and posts actions. A waiting offer or
  answer is in a text box, as it'll be sent and so not redacted, with an *edited* badge. A Lab log
  card lists every note in the trace in order. The picked exchange follows the newest while it's
  the newest. `model.js` gained the peer layer (281 lines), `inspector.js` the live mode (475),
  `styles.css` 189, `index.html` 64.
- **Testing.** `SdpLabTests` (13): loopback's offer and answer, hold and resume, glare settled by
  the implicit rollback, rolling back a held offer, an SDP edited each way (and the checks on
  ours), video added to their side, a codec put first, and actions that can't be taken; the
  options; SIP against a `SIPUserAgent` in the same process (a call, our hold and resume, their
  re-INVITE, our hang-up) and a lab waiting for a call; the server (the state, a POST without the
  page's origin or as text/plain turned away, the events from a given line, the trace); and
  `--trace`'s file. Two more Node tests for the peer layer. Checked by hand in a browser: loopback
  with glare, an edited offer and a hold, and two labs calling each other over SIP with a hold
  and a hang-up.

**Step 5 – browser and WHIP.** The peer page: `harness.html`'s functions with buttons, and a
reporter that posts its transceivers, `getParameters()` for each sender and receiver, and a
flattened `getStats()` once a second (~400 JS). Signalling over the lab's WebSocket; WHIP from
`BrowserWhipServer`. The *peer says* column fills in.

*As built (step 5):*

- **`sdp lab --browser` and `--whip`**, with a new preset, `webrtc-av-opus` (Opus and PCMU; VP8 and
  H.264), as their default: `webrtc-av` has PCMU alone, and a WHIP client sends Opus. Both serve
  this machine only, on the page's port.
- **The lab's classes.** Loopback's hold, edit, glare and rollback are the same against a browser,
  so they moved to a base, `SdpSignallingLab` (383 lines), for any mode where the lab carries the
  SDP, and what one session's controls do to `SdpLabSide` (258). `SdpLoopbackLab` went from 521 to
  94; `SdpBrowserLab` is 426, `SdpWhipLab` 154, `SdpLab` 448, `SdpViewServer` 554.
- **POSTs and server-sent events for the peer page too**, not a WebSocket, for step 4's reasons. The
  page POSTs its offers, answers, reports and what was done there to `/peer`, and `/peer/events` has
  what the lab sends it: descriptions, and a control clicked in the inspector page. Same origin and
  JSON only, as `/lab` is.
- **The peer page** (`peer.html` 50, `peer.js` 421) sends a tone and a counter on a canvas, so it
  asks for no camera or microphone, and plays nothing. Its controls are defined once, there: the same
  ones in the same order as our side's (`SdpLabSide.Actions`), each stream's under its name, and then
  three SIPSorcery has no call for, `replaceTrack`, an encoding on or off (`setParameters`) and
  `RTCRtpTransceiver.stop()`. Stopping a stream and starting it again is its direction,
  `inactive` and back, which keeps the m-line and the transport; `stop()`, which
  can't be undone, is the button to remove it. They go to the lab with each report, so the inspector
  page draws the same ones and a click on either page does the same. Everything that touches the
  peer connection is in one queue.
- **No trickle ICE.** Each description goes with all its candidates, both ways, so an exchange is
  two descriptions and nothing else. The page says when the browser gathered none, as Firefox can on
  a page that isn't capturing (test/browser's README).
- **Crossed offers.** The browser is the polite side (W3C WebRTC section 10.7): when ours has been
  sent, the lab drops the browser's, and the browser takes ours over its own. When ours is still
  held, the browser's rolls it back. A browser's offer that our side refuses is noted, and the page
  told.
- **A session per page.** Our session's ICE credentials, DTLS and m-lines are with the one peer
  connection, so a page that's loaded again needs a new session, and a WHIP client that comes back
  does too. `SdpLabHost` (145) makes them: a new lab, log and trace each time (`--trace`'s second
  file is `lab-2.jsonl`), and the inspector page starts again. One far end at a time: a second page
  is told the lab is taken, and can take it over. A browser needn't send what a page posts as it
  closes, so the lab asks the page it has whether it's still there before it turns another away.
- **What changes between exchanges** wasn't in a trace: ICE and DTLS finish, and the SSRC that
  arrives is known, after the answer. In every mode the lab now looks at our session once a second,
  and when a peer connection's state changes, and writes a `snapshot` with the cause `change` if
  it's different, and a `transport` event if the ICE, DTLS or SCTP state is. The page keeps it apart
  from the exchange's own snapshot, so a cell stays what was negotiated: a direction set for the
  next offer doesn't change it. This is open question 2's poll.
- **The report** (`peerreport.js`, 98) is a `peer` event with a `browser` object in place of a
  snapshot: for each transceiver its direction and current direction, `getParameters()`'s codecs,
  header extensions and encodings, and its RTP streams from `getStats()`; then the DTLS state and
  role, the SRTP cipher, the candidate pair, SCTP and the data channels. It's posted once a second,
  and written when anything but a count changed, or after ten seconds. The browser's name is cut to
  its major version: a full version looks like an address to the redactor.
- **In the page**, State begins with a table of ours and the browser's side by side, and Extensions
  has the IDs the browser sends and reads. Step 6's rules compare the two. The
  page draws again only what's changed, since a live trace now has news for as long as it runs.
  `lab.js` 244 lines, `model.js` 296, `inspector.js` 559, `styles.css` 204.
- **WHIP** (RFC 9725) is a `POST` to `/whip`, answered with 201, all our candidates and a
  `Location`, and a `DELETE` of that. It has one exchange, so our side's controls are for before the
  offer. A client that's refused (422), has deleted its session or lost its connection makes way for
  the next; one that comes while another is connected gets 409. It's the lab's own endpoint, not
  `BrowserWhipServer`, whose page and session are the browser test's. No `PATCH` (trickle, ICE
  restart), and no WHEP.
- **Testing.** `SdpLabFarEndTests` (13), with a peer connection of the library's in the place of the
  page or the client: an offer each way, crossed offers, a held one rolled back, a refused one, when
  a report is written, a page that goes, another that comes, a new session and its trace, and both
  modes over HTTP. Node tests for the report and the model. `SdpLabTests` in `test/browser` is the
  smoke test of [section 7](#7-testing), run against each of its browsers: our offer, the browser's
  media, its direction changed from the inspector page and its own offer, and a reload. That project
  compiles the lab in, since a reference to the CLI would bring FFmpeg, ONNX Runtime and SkiaSharp
  to every job. Tried by hand: every control against Chrome 156, and `ffmpeg -f whip` streaming,
  deleting, coming back, and killed.

**Step 6 – the observed layer.** Two PRs, both done. The first is the counters of
[4.3](#43-counters-step-6) and a benchmark for them. The second is the mismatch rules of
[3.2](#32-layers-and-mismatches) in the CLI, for a live `sdp lab`, drawn on the
[four lanes](#310-the-four-lanes) and not the grid. Its look was mocked up first.

*As built (the counters).* `RtpStreamCountersUnitTest` (14 tests): each way by payload type, header
extension IDs in both of RFC 8285's forms, packets that can't be decrypted with and without keys, one held
for the keys and counted once, SSRCs, FEC, a protection failure, several threads at once, no allocation, and
two sessions over a socket with SDES, where what one counts as sent the other counts as received. The
NACK test checks that a packet sent again is counted again.

*As built (the rules).*

- **The lab had to send something**, or every arrow would say that we don't. `SdpLabMedia` sends a 440 Hz tone, 20
  dB under full scale, on each audio stream and the library's test card (320x240 at 10 frames a second) on each video
  stream, in whatever format is agreed, and follows it as it changes. In loopback the other side has the same. There's no
  H.264 or H.265: the CLI's encoders for those are FFmpeg's, which might not be there, so the page says that the
  lab can't encode it.
- **A SIP loopback never started its sessions**, as nothing in it had needed them started: it does now, once they've an
  answer, as `SIPUserAgent` does.
- **Testing.** `SdpPacketWatchTests` sends a real session real packets from a socket, with a clock of its own, for each
  rule. `SdpLabTests` has both sides' media in six codecs, and a session with only video, and `SdpLabFarEndTests` a page whose
  view differs from ours. `lanes.test.mjs` has the arrows and the box, and `SdpLabTests` in `test/browser` waits for
  every arrow to be solid. Tried by hand: Chrome 156 (its track taken away, H.264 first, a hold), a SIP call between two
  labs, `ffmpeg -f whip`, and a far end that went on sending after an answer that said it wouldn't.

**Step 7 – export, and the softphone's traces.** Markdown for an issue (~150) and the golden test
(~200: a `SdpCorpus` entry per remote SDP and a test method that replays the sequence). The
softphone writes a trace from `OnDescriptionSet` next to its `StreamLog`, and its Diagnostics
gets a Save trace button.

**Step 8 – media previews.** Level meters, thumbnails, sparklines ([3.9](#39-media-second)).

## 7. Testing

- **Steps 0 and 1**: the golden transcripts are the test. They're regenerated with the snapshot
  printed from the new type, and the diff must be only the new lines (extensions, SSRCs). Unit
  tests map each `SdpMediaNegotiation` field into the public record, for an accepted, declined,
  rejected and failed line.
- **Step 2**, in `test/SIPSorcery.Cli.UnitTest` with `SdpCorpus` linked in as the checks are:
  every corpus entry through `sdp explain --json` gives the same decisions and marks as its
  golden transcript. Redaction tests (step 3's, with the redactor): no address, ufrag, password,
  key or fingerprint from the input survives in a redacted trace.
- **Steps 3 to 5**: a smoke test in `test/browser` that opens the page, runs one renegotiation
  in browser mode, and reads the grid's cells back through the DOM. The page's modules get a few
  unit tests for the SDP diff and the cell rules, run with Node where it's installed.
- **Step 6**: the counters are on the packet path: a benchmark, `benchmarks/SIPSorcery/RtpBenchmarks`,
  sends and receives audio and video packets with and without them. Its results are in
  [4.3](#43-counters-step-6).

## 8. Risks

- **Public API.** The snapshot and record types are new public surface that package validation
  will hold us to. They're records of facts that already exist, so they should be stable, but
  their shape will change while the inspector is young. See [open question 1](#9-open-questions).
- **The packet path.** Step 6 adds work per packet. It's off until something asks for the counts, and
  then it's 26 to 40 ns a packet with nothing allocated ([4.3](#43-counters-step-6)).
- **Privacy.** Traces go into public issues. Redaction is the default, and it's tested.
- **Drift from the goldens.** Avoided by printing the goldens from the same snapshot type and
  compiling the same checks.
- **Scope.** The live modes could grow into a softphone. The test for a feature: does it help
  see or drive a negotiation?
- **Class sizes.** The library side adds new files, not lines to `RTPSession` (4,245) or
  `RTCPeerConnection` (3,114) beyond raising the event and calling the snapshot builder
  ([section 4](#4-library-changes)).

## 9. Open questions

1. **Experimental?** Mark the snapshot, record and counter types
   `[Experimental("SIPSORCERY002")]` while the inspector is young, as `TurnServer` is with
   SIPSORCERY001? It makes using them a compile error until it's suppressed, which is heavy for
   read-only types, but it lets their shape change without a breaking-change note. Suggest yes
   for the first release they're in, then drop it.
2. **Poll, or an event for changes outside negotiation?** Suggest the inspector polls
   `GetMediaSnapshot()` once a second, and no new event: a direction set, a track added and an
   SSRC learnt have no one place to raise it from.
3. **Where the standards checks live.** Settled in step 2: files in the CLI that the unit tests link.
   A file in the CLI that the unit tests link (suggested), the
   library as internal with `InternalsVisibleTo("SIPSorcery.Cli")`, or the library as public API
   (an `SdpConformance` class)? The last is useful to applications, but it's a lot of public
   surface for something that will keep changing.
4. **A trace writer for applications.** The record types are plain, so an application can write
   a trace with System.Text.Json and the documented format. Is that enough, or should there be a
   small package with the writer and redactor? Suggest it's enough until someone asks.
5. **The name.** "SDP inspector" and `sipsorcery sdp`? Others: negotiation lab, `sipsorcery
   negotiate`.
6. **The library gaps in [2.4](#24-the-library).** Which are issues of their own?
   - `RTCRtpTransceiver` has no `direction` or `currentDirection` (W3C WebRTC section 5.4):
     suggest an issue, since the browser mode needs to compare them.
   - `OnRemoteDescriptionChanged` is raised before a peer connection has finished applying the
     description: step 1's event works around it; suggest the remarks on the old event say so.
   - `AudioStream.NegotiatedFormat` is stale until the next send: suggest documenting it, or
     clearing it on a negotiation.
   - `GetOrCreateSrtpHandler()` creates as a side effect: leave it.
   - `a=extmap-allow-mixed` isn't handled: not a bug (RFC 8285 section 6 lets an answer leave it
     out), leave it.
   - A remote CNAME from RTCP SDES isn't kept: leave it until the inspector needs it.
7. **The SIP ladder.** The softphone has one. Should the inspector show SIP messages that carry no
   SDP? Suggest no: each exchange names its method, status and CSeq, and nothing more.
8. **The softphone live**, rather than through a saved trace (an "Open in inspector" that streams
   to a running `sdp lab`)? Suggest later, if traces turn out to be too slow a loop.
