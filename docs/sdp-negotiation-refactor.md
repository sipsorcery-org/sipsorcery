# SDP negotiation refactor – plan

How to take SDP offer/answer negotiation out of `RTPSession` and `RTCPeerConnection` and into
classes of its own, fixing on the way the bugs that come from how it's built now. It was written
on 10 December 2026 from master at `2bc8652a8`, prompted by the last three comments on
[issue 1789](https://github.com/sipsorcery-org/sipsorcery/issues/1789). Line numbers are as of
that commit. PR #1996 (`d3f0fec05`) landed the same day; it shifts some later line numbers a
little, and where it changes what's described here, the plan says so. Where something was found
by reading the code and not by running it, it says so.

**Where it's got to** (11 December 2026): step 0 done (bugs 1 and 3, and the audio and text send
format). Step 1 (golden tests) done: test/unit/net/SDP/Golden, with three conflicts it found
added to 1.6 (S14 to S16). Step 2 (shadow mode) done: `SdpNegotiator` in
src/SIPSorcery/net/SDP/Negotiation, run beside `SetRemoteDescription` by the test projects and
agreeing with it over the whole unit suite; what it found is under step 2 in section 3. Step 3
(negotiate, then apply) done: a remote description that fails changes nothing on `RTPSession`, the
ACK's SDP is applied as an answer (S9), and an SDES re-offer may change suite. Step 4 (one
builder) done: `SdpBuilder` and the SIP and WebRTC profiles in src/SIPSorcery/net/SDP/Builder,
making every offer and answer as before except the WebRTC text stream's place. Step 5 (answers
walk the offer) done: an offer's m-line we can't take is rejected with port 0 rather than failing
the offer, answers have the offer's m-lines, protocols and BUNDLE rules, and SDP the parser couldn't
read, or a WebRTC answer that doesn't match our offer, is rejected (S2 to S6, S11, S14, S16).
Step 6 (WebRTC checks first, and the callers) done: `RTCPeerConnection` makes every check before
anything is applied (S1), takes a parsed SDP as it is, and rejects a fingerprint that isn't hex
(S15); `SIPUserAgent` rejects an offer with 488 and a Warning (S8). Step 7 (WebRTC signalling)
done: `RTCPeerConnection` starts in `stable`, checks every description type against the signalling
state, takes provisional answers and rollbacks, rolls our offer back for a remote one, keeps the
pending and current descriptions, and refuses a local description that isn't the one last created
(S10). Step 8 (clean-up) done: `CreateOffer` no longer sets `RequireRenegotiation`, which is now
only the negotiation-needed flag; `SIPUserAgent` knows when its 2xx carried the offer instead of
inferring it; `CreateAnswer` no longer creates streams; and the XML docs say what the code does.
The refactor is complete. What it leaves for later is under "After the refactor" at the end of
section 3.

## Summary

- **Why.** About 2,000 lines of SDP negotiation sit inside the two transport classes, and they
  change the session as they go. Three kinds of bug follow from that, all reported on issue 1789:
  a remote description that fails leaves the session half changed (a rejected re-INVITE leaves the
  call with no codec); each negotiation narrows the track's formats for good (`a=rtcp-fb` lost
  after one re-offer); and answers are built from our streams, not from the offer's m-lines, so
  they don't line up with it. The SDP builders exist twice, once per class, and have drifted
  apart ([section 1.3](#13-the-two-sdp-builders-have-drifted)).
- **The rule.** Where today's behaviour conflicts with the SIP, SDP or WebRTC standards, the
  standard wins, even where something may depend on the old behaviour.
  [Section 1.6](#16-where-todays-behaviour-breaks-the-standards) lists seventeen conflicts, with
  the clause and the step that fixes each.
- **What.** Three pieces, all internal:
  1. a **negotiator** that decides, with no side effects: remote SDP plus a snapshot of our
     tracks in, a decision per m-line (or a failure) out;
  2. an **apply** step in each class that installs a successful decision on the streams, SRTP,
     RTCP, ICE, DTLS and SCTP, and is never reached on a failure;
  3. **one SDP builder** for offers and answers, which answers by walking the offer's m-lines,
     with what differs between SIP and WebRTC behind a small transport profile.

  And each track keeps the formats it supports apart from the ones last agreed.
- **What stays.** The public API: `SetRemoteDescription`, `CreateOffer`, `CreateAnswer`,
  `createOffer`, `createAnswer`, `setRemoteDescription`, the events and the result enum (with
  values added at the end for the new failures). They become thin façades. `VoIPMediaSession` and applications derive from `RTPSession`, so the
  protected surface stays too.
- **How.** Nine steps, each its own PR. Step 0 fixes the two smaller #1789 bugs in place, in a
  way the refactor builds on. Step 1 pins today's behaviour with golden tests before anything
  moves, marking what breaks a standard. Each later step changes no behaviour except the fixes
  it names.
- **What users will notice.** Conformance where there wasn't any: a failed
  `SetRemoteDescription` changes nothing; an answer has one m-line per offer m-line, in order,
  with the offer's protocol, and port 0 for what it can't take; a malformed description is
  rejected whole; `SIPUserAgent` rejects an offer it can't take with 488 and a Warning instead of
  406; `RTCPeerConnection`'s signalling follows the W3C API (rollback, pending and current
  descriptions).
- **Biggest risks.** Regressing one of the many behaviours fixed in this code this year (the
  [appendix](#appendix-behaviours-to-keep) lists them); SRTP and FEC state that is set up in the
  same calls that validate it; and the size of the change in a hot area of the library while
  other fixes keep landing in it.

## 1. Where things are now

### 1.1 The code

| Where | Lines | What it does |
|---|---|---|
| `RTPSession.SetRemoteDescription` | 1210–1707 | Matches each remote m-line to a stream, intersects formats, sets up SDES, FEC, RTP events, directions, destinations, RTCP; checks compatibility near the end. |
| `RTPSession.CreateOffer` / `CreateAnswer` | 990–1089 | Pick the streams, then call `GetSessionDescription`. |
| `RTPSession.GetSessionDescription` | 2379–2653 | The SIP SDP builder: connection address, one m-line per stream, SDES crypto lines and keys, b=TIAS. |
| `RTPSession.SetLocalTrackStreamStatus` | 2293–2344 | Direction of the local track from the remote one. |
| `RTCPeerConnection.setRemoteDescription` | 926–1136 | DTLS fingerprint checks, then the base method, then ICE, DTLS role, candidates, SCTP, signalling state. |
| `RTCPeerConnection.createOffer` / `createAnswer` | 1496–1630, 1677–1808 | Header extensions (written out four times), MID extension, setup roles, version. |
| `RTCPeerConnection.createBaseSdp` | 1848–2084 | The WebRTC SDP builder: one m-line per stream, the data-channel line, ICE, BUNDLE. |
| DTLS role, fingerprint, MID and BUNDLE helpers | 1146–1495 | |

`RTCPeerConnection` derives from `RTPSession`, so `SetRemoteDescription` exists once and the
WebRTC class wraps it. The builders exist twice.

### 1.2 What's wrong with the shape

1. **Changes first, checks after.** `SetRemoteDescription` clears every stream's remote track
   up front (1251–1264, which also resets the FEC receive state), sets MIDs, switches SRTP on or
   off, records FEC payload types, closes RTCP sessions, moves destinations, swaps the ULPFEC
   encoder and decoder, and replaces `LocalTrack.Capabilities` (1463), all before it checks that
   any formats are left (1589–1610). The crypto checks (1351–1402) return in the middle of the
   loop, after earlier streams were already changed. On a failure the earlier m-lines are fully
   applied, the current one partly, and the later ones are left with no remote track; the
   formats-negotiated events, `RemoteDescription` and `RequireRenegotiation` are never updated.
   `SIPUserAgent` answers the re-INVITE with 406 and keeps the call going in that state
   (SIPUserAgent.cs:1337–1345).

   Some of those changes can't be undone at all. Closing an RTCP session sends a BYE and the
   session can't be reopened; the stream keeps the closed object. A new SRTP context goes live
   at once through delegates already installed, and a failed `SetupRemote` has already
   overwritten the crypto descriptions. Buffered packets are delivered to the application
   (`DrainPendingSecurePackets`) partway through. There's no lock between this and the send and
   receive threads, which see each change as it's made.

   `RTCPeerConnection.setRemoteDescription` does the same one level up: it sets
   `remoteDescription` (960) and adds to the header extension map (963–978) before its only
   signalling-state check (an offer after our offer, 982–987), and returns
   `DataChannelTransportNotSupported` (1031) after the base method has applied everything.
2. **One list, two meanings.** `MediaStreamTrack.Capabilities` is both what the application
   gave the track and what the last negotiation agreed. Every negotiation starts from the last
   result (line 1421), so it can only narrow. Once a re-offer has left something out (a codec, a
   feedback type), no later offer gets it back. The agreed list is the remote's entries
   (`GetCompatibleFormats` returns its first argument's, SDPAudioVideoMediaFormat.cs:661–697), so
   payload IDs, fmtp and feedback all become the remote's. The lists are also shared by
   reference: the constructor keeps the caller's list, the `LocalTrack` setter adds
   telephone-event to it in place (MediaStream.cs:445–448), and after 1463 the local and remote
   tracks hold the same list object.
3. **Answers are built from our streams.** Both builders loop over our streams and look up each
   one's place in the offer (`SDP.GetIndexForMediaType`). RFC 3264 section 6 needs the
   opposite: one answer m-line per offer m-line, same media type, in the same order, rejected
   with port 0 where we can't take it. `RTPSession.CreateAnswer` at least picks its streams in
   the offer's order (1060–1081), but only for audio, video and text lines. `createBaseSdp`
   appends a stream of ours the offer doesn't have (RTCPeerConnection.cs:1964–1972), which is
   right in an offer and wrong in an answer. Since #1996 both builders patch the answer
   afterwards with a port-0 line for each offer m-line that no stream answered
   (`SDP.AddRejectedMedia`), and the parser keeps m-lines of types it doesn't know, so an
   unknown type, `m=image` or a second data-channel line now gets a rejected line. The answer is
   still built from our streams, though: what's appended stays, and a line the parser dropped
   still gets nothing.
4. **Builders with side effects.** Building a SIP answer completes the SDES key exchange
   (`SetupLocal`, `SetSecurityContext`, RTPSession.cs:2571–2645) and throws, uncaught, when
   there's no crypto to answer, after earlier m-lines' keys were installed. Building an offer
   records the FEC payload types and rewrites the video track's formats (`PrepareFecOffer`,
   RtpFecPayloadTypes.cs:84–134). Building a WebRTC offer or answer rewrites header extension IDs
   on the tracks. `GetMediaStreams` (2697–2719) gives a stream that has only a remote track an
   inactive local one, which is then declined in every later SDP. Every build bumps the o= version
   if the SDP changed, even one only made to look at. Whether the builder is making an offer or
   an answer is inferred from `RemoteDescription` and the `RequireRenegotiation` flag (2514,
   2573), which `RTPSession.CreateOffer` sets and `RTCPeerConnection.createOffer` doesn't.
5. **Copies.** The header-extension loop is written out four times in `RTCPeerConnection`
   (audio and video, in `createOffer` and `createAnswer`), and the m-line loop twice.

### 1.3 The two SDP builders have drifted

| | SIP (`GetSessionDescription`) | WebRTC (`createBaseSdp` and callers) |
|---|---|---|
| Answer m-line order | our streams, in the offer's order (`CreateAnswer` 1060–1081) | our streams, placed by index |
| Offer m-lines we have no stream for | left out; since #1996 rejected with port 0 afterwards | left out, except one data-channel line; since #1996 rejected with port 0 afterwards |
| Our streams the offer lacks | left out (right) | appended (wrong in an answer) |
| Text streams | placed by index | not handled: after a remote description a text stream gets m-line 0 and mid "0", like audio (1941–1962; from reading). Placed by index since step 4. |
| Rejected stream (no formats, placeholder track, offer's port 0) | port 0 (2521–2523) | none for a stream's own line; only the #1996 patch for lines no stream answers |
| Connection address | relay, srflx, application's, OS route (1100–1141, 2381–2465) | ICE default candidate |
| Crypto | SDES lines, and the keys set up while building | DTLS fingerprint and setup role |
| `b=TIAS` | yes (2556) | no |
| Header extensions | none | yes, plus the MID extension |
| BUNDLE group | none | always, empty mids included |
| ICE candidates | none | yes |
| Marks a pending offer (`RequireRenegotiation`) | `CreateOffer` sets it | `createOffer` doesn't; `setLocalDescription` tracks the signalling state instead |

### 1.4 Bugs this fixes

From issue 1789 (all reproduced by the reporter on 10.0.21 and master `e8c4f643`):

| Comment | Bug | Fixed in |
|---|---|---|
| [7592763038](https://github.com/sipsorcery-org/sipsorcery/issues/1789#issuecomment-7592763038) | A rejected re-INVITE leaves the audio track with no codec: the call goes silent and no later offer is accepted. | Step 0 (codec checks), step 3 (every failure) |
| [7593036386](https://github.com/sipsorcery-org/sipsorcery/issues/1789#issuecomment-7593036386) | Answer m-lines don't match the offer: unknown types dropped, a malformed m-line dropped silently, one data-channel line for two, `a=group:BUNDLE  1` with an empty mid. #1996 fixed the unknown type and the second data-channel line; the rest is open. | Step 5 |
| [7593098346](https://github.com/sipsorcery-org/sipsorcery/issues/1789#issuecomment-7593098346) (rtcp-fb) | Answers lose `a=rtcp-fb` for good after one re-offer without it. | Step 0 |

Found while writing this plan, by reading (not yet reproduced):

- An `m=image`-only re-INVITE (T.38) is accepted: `SetRemoteDescription` only looks at audio,
  video and text lines (1272), finds none, clears every stream's remote track (1251–1264) and
  returns OK. Before #1996 the answer had no m-lines at all; now it has the image line rejected,
  but the session is still left with no remote tracks.
- A WebRTC text stream is placed at m-line 0 with mid "0" in answers and re-offers.
- Audio and text streams pick their send payload type once, on the first send, and never again
  (`sendingFormatFound` in AudioStream.cs:119–126 and TextStream.cs:49–53; video resets it in
  `ResetSendingFormat`). After a re-INVITE that changes the codec or its payload ID, audio goes
  on out with the old payload type.
- `RTCPeerConnection.setRemoteDescription` keeps the remote description and header extension
  map of a description it then rejects (wrong signalling state), and reports
  `DataChannelTransportNotSupported` for a description it has already applied. It rejects an
  offer after our offer, but not an answer when there's no offer outstanding.
- Remote input that ends in an exception rather than a result: an unparseable `c=` address
  (`IPAddress.Parse`, RTPSession.cs:1771), and no `c=` at all without rtcp-mux (a null
  reference at 1551). Both are caught and returned as `Error`, after the state changes above.

### 1.5 Callers that lean on today's behaviour

- **`SIPUserAgent`** answers a failed `SetRemoteDescription` on an INVITE or re-INVITE with 406
  (SIPUserAgent.cs:948–955, 1339–1345). For an INVITE without SDP it makes the offer and then
  applies the answer in the ACK as `SdpType.offer` (993; applied as an answer since step 3). A
  failure on the answer to our own re-INVITE is ignored without a log (1979). Once offers and
  answers are negotiated differently (2.3), the ACK has to be applied as an answer.
- **`WebRTCWebSocketClient`** closes the peer connection when `setRemoteDescription` fails and
  then still creates an answer for the offer (WebRTCWebSocketClient.cs:148–160). Once a failure
  changes nothing, that would answer the previous offer.
- **`TextPeerConnection`** (softphone, src/Softphone/shared/TextPeerConnection.cs:72–73)
  derives from `RTCPeerConnection`, overrides `CreateOffer` and `CreateAnswer` and adds `a=dcmap`
  to the data-channel line after the base has built it. It's the SIP leg `SIPUserAgent` drives,
  so the `IMediaSession` overloads on `RTCPeerConnection` are used for real, not only in tests.
- The other WebRTC helpers (`WebRTCWebSocketPeer`, `WebRTCRestSignalingPeer`, WHIP/WHEP), the
  CLI and the softphone close, throw or return an error on a failed set. None of them depend
  on what's left behind.

### 1.6 Where today's behaviour breaks the standards

**The rule for this work** (10 December 2026): where existing behaviour conflicts with the SIP,
SDP or WebRTC standards, the standard wins, even where an application or a peer may have come to
depend on the old behaviour. Each such change is named in its PR and the release notes, with
the clause. What we send and how we respond must conform. Leniency in what we accept from a peer
stays only where no standard puts a MUST on the receiver, and each such tolerance is listed
below so it's a decision rather than an accident.

The clauses were checked against the RFC text and the W3C Recommendation of 13 March 2025.

| # | Today | The standard | Step |
|---|---|---|---|
| S1 | A remote description that fails leaves the session changed (1.2). | RFC 3261 §14.1: after a non-2xx to a re-INVITE "the session parameters MUST remain unchanged". RFC 9429 §5.9: "the session MUST be restored to the state it was in before". | 0 (codecs), 3, 6 (done) |
| S2 | Answers don't have one m-line per offer m-line in the offer's order: WebRTC answers add streams the offer didn't have, and a line the parser dropped gets none. (Lines no stream answers have been rejected since #1996.) | RFC 3264 §6: "The answer MUST contain exactly the same number of "m=" lines as the offer", matched "based on their order"; §6.1: the media type "MUST match that of the offer". RFC 9429 §5.3.1. | 5 (done) |
| S3 | WebRTC answers never reject a stream's own line with port 0; since #1996 only lines no stream answers are rejected, as a patch after the answer is built. | RFC 3264 §6: to reject, the port "MUST be set to zero", and of the formats "At least one MUST be present". RFC 9429 §5.3.1: no common format means the section "is rejected". | 5 (done) |
| S4 | WebRTC answers use our configured protocol (`UDP/TLS/RTP/SAVP` or `SAVPF`, `UDP/DTLS/SCTP`) whatever the offer had (RTCPeerConnection.cs:219–238, 1980, 2023; from reading). | RFC 9429 §5.3.1: "the `<proto>` field MUST be set to exactly match" the offer's. | 5 (done) |
| S5 | `a=group:BUNDLE` with an empty mid when an offer line has no `a=mid`; rejected lines left in the group. | RFC 5888 §6: if any m line has no mid "the application MUST NOT perform any grouping". RFC 9143 §7.3.3: a rejected section's tag "MUST NOT" be placed in the BUNDLE group. RFC 9429 §5.3.1: an answer has `a=mid` "if and only if present in the offer". | 5 (done) |
| S6 | A malformed m-line is dropped and the rest of the description accepted. Since #1996 a payload type out of range is skipped the same way, and a description that doesn't parse at all is a result rather than an exception (which stays). | RFC 9429 §5.8: "the parser MUST stop with an error and reject the session description". W3C WebRTC §4.4.1.4: invalid SDP syntax rejects. | 5 (done) |
| S7 | Audio and text keep sending the payload type of the first negotiation after a renegotiation changes it (1.4). | RFC 3264 §7: the offerer "MUST send using a media format listed in the answer"; §5.1 and §6.1: with the payload type numbers from the answer (offerer) or the offer (answerer). | 0 (done) |
| S8 | `SIPUserAgent` rejects an offer it can't accept with 406 and no Warning. | RFC 3261 §13.3.1.3: a UAS rejecting an offer "SHOULD return a 488 (Not Acceptable Here)" with a Warning explaining why (§20.43: 304 media type, 305 media format); §14.2 the same for re-INVITEs. 406 is about the Accept header (§21.4.7). | 6 (done) |
| S9 | For an INVITE without SDP, the answer in the ACK is applied as an offer. | RFC 3261 §13.2.1: "the offer is in the 2xx, and the answer is in the ACK". | 3 (done) |
| S10 | WebRTC signalling: `signalingState` starts as `closed`; an answer is accepted in `stable`; `pranswer` and `rollback` are treated as answers; a remote offer in `have-local-offer` is refused; `setLocalDescription` accepts any SDP and applies none of it; `pendingLocalDescription` and `pendingRemoteDescription` are always null. | W3C WebRTC §4.4.1.1: starts "stable"; §4.4.2: an offer invalid for the state rolls back the local one first, SDP that differs from the last one created is an `InvalidModificationError`, pending and current descriptions as defined there. RFC 9429 §5.6: an answer only in `have-local-offer` or `have-remote-pranswer`; §5.7: rollback. | 7 (done) |
| S11 | A remote WebRTC answer is not checked against the offer: its m-line count, media types, and feedback the offer didn't have (to check in step 1). | RFC 9429 §5.8.3: count, media type and protocol "MUST exactly match", else "processing MUST stop and an error MUST be returned"; §5.11: unoffered RTCP feedback "MUST result in an error". | 5 (done) |
| S12 | A removed track's m-line can drop out of the next offer when its RTCP session isn't running (`GetMediaStreams`, RTPSession.cs:2705–2714; from reading). | RFC 3264 §8: "Deleted media streams from a previous SDP MUST NOT be removed in a new SDP"; §8.2: they stay with port zero. | 4 (done) |
| S13 | Nothing checks that a payload type number keeps one codec through a session. | RFC 3264 §8.3.2: the mapping "MUST NOT change for the duration of a session". | 1 (checked by the golden sequences), 4 (done) |
| S14 | A session without SDES answers an `RTP/SAVP` offer with `a=crypto` as `RTP/AVP` with no crypto, rather than rejecting the stream (found in step 1). | RFC 4568 §7.1.2: the answerer "MUST either accept one (and only one) of the crypto lines for that media stream, or it MUST reject the media stream"; §5.1.2 the same. | 5 (done) |
| S15 | A DTLS fingerprint that isn't hex bytes is accepted; only the hash name is checked (`RTCDtlsFingerprint.TryParse`; found in step 1). | RFC 8122 §5: `fingerprint = 2UHEX *(":" 2UHEX)`. RFC 9429 §5.8: SDP that isn't well formed is rejected. | 6 (done) |
| S16 | When an offer lists `telephone-event/48000` before `telephone-event/8000` (Chrome, Safari, FreeSWITCH), the answer agrees on the 48 kHz one beside 8 kHz codecs (found in step 1). | RFC 4733 §2.1: events "MUST use the same sequence number and timestamp base as the regular audio channel". The RFC has no rule on the rate itself; a 48 kHz event clock can't share an 8 kHz audio stream's timestamps. | 5 (done) |
| S17 | An answer's agreed formats carry the offer's fmtp, copied back, and so do our offers after an exchange. Where a codec's fmtp is each side's own, we told the far end its own parameters: an iPhone's Opus `maxplaybackrate=16000` never reached the desktop, and Firefox's VP8 `max-fs` went back as ours (found adding Opus to the iOS softphone). | RFC 7587 §7.1: Opus parameters of an offer and an answer "are completely orthogonal"; unknown ones "MUST be removed from the answer". RFC 7741 §6.1: VP8's "signal the capabilities of a receiver". AV1 RTP §7.2.3: the answerer "MAY declare its own media configuration". RFC 4733 §7.1.1: events "supported by the implementation". RFC 6184 §8.2.2, RFC 7798 §7.2.2, RFC 9628 §6.1.2: H.264, H.265 and VP9's configuration is used symmetrically, but the level within each codec's rules, the receive limits and the parameter sets are each side's own ("Parameter sets included in an answer are independent of those parameter sets included in the offer"). | after the refactor (done) |
| S18 | An offered H.264, H.265 or VP9 format is agreed whenever its codec matches one of ours, whatever its configuration: a session that declared only Constrained Baseline answered Chrome's Main and High, and sent Safari's Constrained High. An H.264 format without packetization-mode, which is mode 0, is agreed too (Firefox offers one), and our offer of an H.264 format without the parameter says mode 0, yet `H264Packetiser` fragments with FU-A (found after S17). | RFC 6184 §8.2.2: "the answerer MUST either maintain all configuration parameters or remove the media format (payload type) completely" if one or more of the values aren't supported; RFC 7798 §7.2.2 and RFC 9628 §6.1.2 the same for H.265 and VP9. RFC 6184 §8.1: "When the value of packetization-mode is equal to 0 or packetization-mode is not present, the single NAL mode MUST be used"; §6.2: in that mode "STAPs, MTAPs, and FUs MUST NOT be used." | after the refactor (done) |
| S19 | A remote answer's formats are put in the order of our offer, so we send our own first choice of the codecs it agreed, whatever its order. | RFC 3264 §7: the offerer "SHOULD use the first media format listed in the answer when it does send". RFC 9429 §5.3.1: an answerer with codec preferences lists the codecs in their order, "regardless of the order in the offer". | after the refactor (done) |

Two places where the standards differ, and which one wins:

- **A remote offer in `have-local-offer` (glare).** JSEP §5.6 makes it an error; the W3C API
  rolls back the local offer and applies the remote one. `RTCPeerConnection` mirrors the W3C
  API, so W3C wins there. For SIP, glare is a `SIPUserAgent` matter (491 Request Pending, RFC
  3261 §14.2), and it has no 491 path today; to check, outside this plan.
- **SIP versus WebRTC answers that leave out an m-line.** For WebRTC, RFC 9429 §5.8.3 makes it an
  error, so it's rejected. For SIP, RFC 3264 puts no rule on the receiver, so taking the
  left-out line as declined (#1923, for LiveKit) stays: a tolerance, listed in
  [open questions](#6-open-questions).

## 2. The target design

### 2.1 Pieces

```
             RTPSession / RTCPeerConnection (public API, unchanged)
                 │                                   │
  SetRemoteDescription                      CreateOffer / CreateAnswer
                 │                                   │
                 ▼                                   ▼
  SdpNegotiator.Negotiate(remote, snapshot)   SdpBuilder.BuildOffer / BuildAnswer
     → NegotiationResult (pure)                  (+ ISdpTransportProfile: SIP or WebRTC)
                 │ OK?                               → SDP + what to install (pure)
                 ▼                                   │
  ApplyNegotiation (RTPSession)                      ▼
  + ApplyWebRtc (RTCPeerConnection)          session installs local keys, extension IDs
```

**`SdpNegotiator`** (internal, stateless). In: the remote SDP, whether it's an offer or an
answer, and a snapshot of our side: per stream its kind, supported formats, agreed formats,
default and current direction, `NoDtmfSupport`, redundancy and FEC settings, SRTP mode and
state, previous MID; for the session, whether media is multiplexed and the previous remote
description. Out: either a failure (`SetDescriptionResultEnum`) or, per remote m-line:

- the stream it maps to (kind and index, or a new one), or rejected and why;
- the agreed formats in priority order, the telephone-event IDs (negotiated and offered), the
  FEC pair;
- the remote and local directions, the remote RTP and RTCP end points;
- the crypto chosen (suite and tag) or plain RTP;
- the MID and header extensions;

plus our streams the remote description left out (an answer that omits a line). Everything in
`SetRemoteDescription` that decides moves here: format intersection and sorting, the
telephone-event rules (1471–1528), port-0 declines (1312–1339), best-effort SDES (1344–1403),
FEC selection, direction (`SetLocalTrackStreamStatus`), omitted m-lines (1619–1643).

**Apply** (`RTPSession`, private; what it does to the streams and their tracks has since moved to the
internal `SdpNegotiationApplier`, which needs no session or sockets). Runs only on a result that
succeeded, in a fixed order, with what can't be undone last:

1. create streams for new m-lines; set remote tracks (only on streams whose m-line changed,
   instead of clearing them all first) and MIDs;
2. formats, event IDs, RTCP clock rate, resend buffer, the send format reset for every kind (not
   only video), directions, destinations;
3. FEC: record the payload types, enable or disable ULPFEC;
4. SRTP: `SetupRemote`, which can no longer fail here because the negotiator already checked,
   then the security context and the buffered packets;
5. close RTCP for declined and left-out streams;
6. `RemoteDescription`, `RequireRenegotiation`, then the events.

A stream's agreed state (formats, event IDs, send format) could become one immutable object
swapped in a single assignment, so the receive thread sees the old state or the new one and
never half of each. Worth doing in step 3 if it doesn't grow the change too much; otherwise
after. (Not in step 3: it would have touched every reader of the formats on the send and receive
paths. Left for after step 5.)

`RTCPeerConnection` adds its own apply after it: MID header extension, ICE and DTLS roles, DTLS
transport, ICE credentials and restart, candidates, SSRC attributes, SCTP, signalling state.
All of `RTCPeerConnection`'s checks (fingerprint, signalling state, data-channel transport) run
before the negotiator, so nothing is kept from a description that's rejected.

**`SdpBuilder`** (internal). `BuildOffer` keeps today's ordering rules: existing m-lines keep
their place, new streams are appended (RFC 3264 section 8). `BuildAnswer` walks the offer's
m-lines ([2.2](#22-answers-walk-the-offer)). It takes the mode as a parameter instead of
inferring it, and returns the SDP and what has to be installed for it (local SDES keys, header
extension IDs) instead of installing them; the session does that after. What differs between
SIP and WebRTC sits behind an `ISdpTransportProfile`:

| | SIP profile (`RTPSession`) | WebRTC profile (`RTCPeerConnection`) |
|---|---|---|
| Connection address and port | per stream, from relay/srflx/application/OS route | ICE default candidate, one port |
| Security | SDES lines (mandatory or best effort) | fingerprint, setup role |
| Transport attributes | `b=TIAS` | rtcp-mux, `a=rtcp`, ICE ufrag/pwd/options, candidates |
| Header extensions | none (could be added later) | negotiated map, MID extension |
| Grouping | none | BUNDLE |
| Extra m-lines | none | the data-channel line |

The four header-extension loops become one function used by both offer and answer.

### 2.2 Answers walk the offer

For each offer m-line, in order (RFC 3264 §6, RFC 9429 §5.3.1):

- **Audio, video or text with a stream that can take it:** an accepted line with the offer's
  media type and exactly its protocol, our formats from the negotiation, and the offer's MID if
  it had one.
- **Anything else** (no formats in common, a type we don't handle, `m=image` without T.38
  support, a second data-channel line, the offer's own port 0): a rejected line, port 0, the
  offer's media type and protocol and its format list (at least one format must be there), no
  other attributes. In a BUNDLE answer a rejected line's mid is left out of the group (RFC 9143
  §7.3.3). An offerer-tagged section rejected for want of a codec in common takes the whole group
  with it (RFC 9429 §5.3.1, citing RFC 9143 §7.3.3); one rejected for a reason JSEP doesn't list
  (a media type we don't know) hands the tag to the next section in the group (RFC 9143 §7.3.1).
- **An offer with a line that has no MID** gets an answer with no `a=mid` on that line and no
  `a=group` at all (RFC 5888 §6, RFC 9429 §5.3.1). The empty mid in the group is what the
  reporter saw.

Our streams the offer doesn't have are left out of the answer; they wait for our next offer
(`onnegotiationneeded`, `RequireRenegotiation`). `SDP.AddRejectedMedia` and
`SDPMediaAnnouncement.CreateRejected` (#1996) already build the rejected lines; `BuildAnswer`
makes them part of the walk instead of a patch afterwards.

**A description that doesn't parse is rejected whole** (RFC 9429 §5.8; for SIP, the 488 of
S8). The parser stays lenient for everything else that uses it, but records what it couldn't
parse on the `SDP` object, and `SetRemoteDescription` fails on a description that has any. That
also does away with the off-by-one positions after a dropped line: `GetIndexForMediaType`
counts positions in the parsed list, and answers stop using it.

**A remote answer is checked against our offer** before it's negotiated (RFC 9429 §5.8.3 and
§5.11, for WebRTC): the same number of m-lines, media types and protocols, and no RTCP feedback
we didn't offer. For SIP, the LiveKit tolerance (1.6) stays. A protocol that differs from the
offer's only in the feedback profile's F (`UDP/TLS/RTP/SAVP` and `UDP/TLS/RTP/SAVPF`) is accepted
with a warning: pion, webrtc-rs, werift and aiortc answer `SAVPF` whatever the offer has, and
SIPSorcery before this refactor answered with its own configured profile, so holding to §5.8.3
there refused calls that had always worked (the webrtc-interop Peer Connection test against those
four). §5.1.2 says the F "simply controls the timing rules used for RTCP feedback".

### 2.3 Supported and agreed formats

`MediaStreamTrack` gets an internal `SupportedCapabilities`, set by the constructor and
`RestrictCapabilities`, never by negotiation. It starts as the same list as `Capabilities`, not a
copy: applications and tests change `track.Capabilities` in place before the first negotiation
(the PlaySounds example clears it and adds a codec), and a copy would ignore that. Negotiation
never writes into that list; the agreed list is always a new one, so the two part at the first
negotiation. `Capabilities` keeps its meaning for everything that reads it today (sending,
receiving, the formats-negotiated events): the formats agreed.

- A **remote offer** is negotiated against `SupportedCapabilities`. The agreed formats take the
  offer's payload IDs, as now (`AreMatch` ignores IDs).
- A **remote answer** is negotiated against what we offered, which is `Capabilities` at the time
  of the offer, as now, or the formats codec preferences chose for it (`MediaStream.OfferedFormats`).
  The agreed formats are in the answer's order (S19).
- **fmtp** (S17, after the refactor): the local track's agreed formats have the remote party's
  payload types, and our own fmtp where a codec's fmtp is each side's own declaration (Opus, VP8,
  AV1, telephone-event; `SdpNegotiator.IsFmtpEachSidesOwn`). The remote track's have the remote
  party's fmtp, what it asked us to send, and so do `GetSendingFormat` and the formats-negotiated
  events. H.264, H.265 and VP9 mix the two (`SdpFmtpConfiguration`): their configuration is used
  symmetrically (RFC 6184 §8.2.2, RFC 7798 §7.2.2, RFC 9628 §6.1.2), so an answer has the offer's
  configuration (H.264's profile and packetization-mode, H.265's profile, tier and tx-mode, VP9's
  profile-id) with our own level within each codec's rules and the rest of our own parameters; the
  local track after their answer to our offer has ours. RED and rtx keep the offer's: their fmtp
  names the m-line's payload types.
- **Which configurations are agreed** (S18, after the refactor): since an answer has to keep an
  H.264, H.265 or VP9 format's configuration, an offered or answered one is agreed only if a
  format of ours covers it (`SdpFmtpConfiguration.Covers`, which `GetCompatibleFormats` uses).
  H.264: packetization mode 1, the only one `H264Packetiser` sends (theirs saying so, since
  without the parameter it's mode 0; ours saying so or leaving it out, and then our offers add
  `packetization-mode=1`), and the same sub-profile of RFC 6184 Table 5 at any level, so `42e01f`
  and `4d801f` are both Constrained Baseline; Baseline and Constrained Baseline cover each other.
  H.265 and VP9: the same configuration (`IsSameConfiguration`). A stream with no local track
  takes the remote formats SIPSorcery could send, so not H.264 in mode 0.

  Why Baseline and Constrained Baseline cover each other: Constrained Baseline is the part of
  Baseline every encoder and browser uses (none uses Baseline's FMO, ASO or redundant slices,
  and FFmpeg doesn't decode FMO), and libwebrtc offers both for the same encoder and decoder.
  Without it, an application declaring `packetization-mode=1` alone, which is Baseline (RFC 6184
  §8.1) and what several examples declare, would get no H.264 from Firefox or Safari, which
  offer only Constrained Baseline (and Safari Constrained High), and a session declaring
  Constrained Baseline none from SIP phones offering Baseline (`42801f`). Nothing else covers
  another profile: an encoder set up for Main or High can use what Constrained Baseline and
  Constrained High leave out (CABAC, B-frames), so libwebrtc keeps them apart too.

  The rule is the same for a remote answer. A compliant answer keeps our configuration, so it's
  agreed; one that changes an offered payload type's configuration (mode 0, or a profile other
  than Baseline for Constrained Baseline) loses that format, as one with `packetization-mode=0`
  already did, and with nothing left it fails like any answer with no format in common. That
  isn't kept as a tolerance: we'd send FU-A to a peer that said mode 0, or receive a profile we
  didn't declare.
- **Our offers** are built from `Capabilities`, as now, unless the stream's transceiver has codec
  preferences (`RTCRtpTransceiver.setCodecPreferences`): then from `Capabilities` with the preferred
  codecs it lacks added from `SupportedCapabilities`, chosen and ordered by the preferences (RFC
  9429 §5.2.1, §5.2.2). Whether a re-offer should offer every
  supported format again is a choice the standards leave open; see
  [open questions](#6-open-questions). Either way, a payload type number keeps one codec for
  the whole session, in every offer and answer the builder makes (RFC 3264 §8.3.2); and in a
  WebRTC re-offer, formats the last answer didn't have go after the ones it did (RFC 9429
  §5.2.2).
- **What we send** uses the format and payload type the latest exchange agreed (RFC 3264 §7,
  §5.1, §6.1), so apply resets every stream's send format, not just video's (S7).
- **Video and FEC:** the formats a video stream negotiates from come from
  `RtpFecPayloadTypes.GetNegotiationCapabilities` (RtpFecPayloadTypes.cs:204–239), which reads
  `LocalTrack.Capabilities` itself. It takes the base list as a parameter instead. Its state is
  kept per `MediaStream` object for the session's life (`_states`, never pruned), and
  `SetNegotiationScope` overwrites the scope the last offer prepared; the negotiator passes the
  scope in rather than setting it.

### 2.4 Failures change nothing

| Check | Today | After |
|---|---|---|
| No formats in common (audio, video, text) | after the stream was changed (1589–1610) | negotiator |
| RTP/SAVP without usable crypto, `SetupRemote` failing | mid-loop (1351–1402) | negotiator; apply can't fail |
| FEC payload types inconsistent | `RecordNegotiatedFormats` validates and records in one call (1453) | validation in the negotiator, recording in apply |
| DTLS fingerprint | before anything (935–958) | unchanged |
| Signalling state (offer after offer) | after `remoteDescription` and the extension map were set (982–987) | before anything |
| Data-channel transport | after the base method applied everything (1031) | before anything |
| Redundancy and FEC settings that don't validate (`ValidateRedundancy`, `EnableUlpfec` throwing) | after the stream was changed (1569–1580) | validated in the negotiator, so apply doesn't throw on them |
| Remote input that throws (`IPAddress.Parse` on `c=`, no `c=` without rtcp-mux) | caught, `Error` returned, state as far as it got (1702–1706) | negotiator, as a result; a bad remote SDP is a result, never an exception |
| A line the parser couldn't read (S6) | dropped, the rest accepted | before anything: the whole description is rejected |
| A WebRTC answer that doesn't match our offer (S11) | not checked | before anything |
| Signalling state for every type, including `pranswer` and `rollback` (S10) | offer after offer only | before anything, per W3C and RFC 9429 §5.6 |

### 2.5 The public surface that stays

| Entry point | Today | After |
|---|---|---|
| `IMediaSession.SetRemoteDescription` / `RTPSession.SetRemoteDescription` (virtual) | decides and changes as it goes | snapshot, negotiate, apply |
| `RTCPeerConnection.setRemoteDescription` / its `SetRemoteDescription` override | checks, base, WebRTC changes | all checks, then base, then WebRTC apply |
| `CreateOffer` / `createOffer` (virtual / not) | two builders | `SdpBuilder.BuildOffer` with the SIP or WebRTC profile |
| `CreateAnswer` / `createAnswer` | two builders | `SdpBuilder.BuildAnswer` |
| `GetOrCreateAudioStream` / `Video` / `Text`, `GetNext*StreamByLocalTrack` (protected virtual) | called during negotiation | called by apply only |
| `RequireRenegotiation` (virtual; `RTCPeerConnection`'s override raises `onnegotiationneeded` 100 ms later) | infers offer vs answer for the builder | kept for `onnegotiationneeded`; the builder is told the mode |
| `OnAudioFormatsNegotiated`, `Video`, `Text` (+ByIndex), `OnRemoteDescriptionChanged`, `onsignalingstatechange` | raised as now | raised by apply, after everything else, and never on a failure |
| `SetDescriptionResultEnum` | 16 values (`NoLocalMedia` and `DtlsFingerprintInvalid` are never returned) | new values, added at the end: one for a description that doesn't parse (S6), one for a remote answer that doesn't match the offer (S11), and one for the wrong signalling state that isn't about an offer after an offer (S10) |
| `setLocalDescription` | sets the signalling state, applies nothing | checks the SDP is the one last created (S10), and holds it as the pending description until the answer |

In this repository only `RTCPeerConnection` and the softphone's `TextPeerConnection` override
any of these; `VoIPMediaSession`, `AudioSendOnlyMediaSession` and `EchoMediaSession` only
subscribe to the formats-negotiated events. Applications outside it may override more.

## 3. Steps

Each step is one PR, and only the ones marked change behaviour.

| Step | What | Size | Behaviour change |
|---|---|---|---|
| 0 | Fix #1789 bugs 1 and 3 in place | S | yes: the two fixes, and the send format (S7) |
| 1 | Golden tests for today's behaviour | M | no |
| 2 | Negotiator in shadow mode | L | no |
| 3 | `SetRemoteDescription` = negotiate, then apply | M | yes: failures change nothing |
| 4 | One builder, offers first | L | only where an offer breaks a rule: the WebRTC text stream's m-line index, a removed stream's m-line kept (S12), payload type numbers kept (S13) |
| 5 | Answers walk the offer, and SDP that breaks the rules is rejected | M | yes: bug 2, S2–S6, S11 |
| 6 | `RTCPeerConnection.setRemoteDescription` checks first; the callers | S | yes: rejected descriptions leave nothing behind; 488 with a Warning (S8); the ACK as an answer (S9) |
| 7 | WebRTC signalling per the W3C API | M | yes: S10 |
| 8 | Clean-up | S | only `RequireRenegotiation` after `CreateOffer` |

**Step 0 – bugs 1 and 3 in place.** Add `SupportedCapabilities` to the track (2.3) and
negotiate remote offers against it, passing it to `GetNegotiationCapabilities` for video. Before
the loop in `SetRemoteDescription` changes anything, work out each audio, video and text
stream's agreed formats and return `AudioIncompatible`, `VideoIncompatible` or
`TextIncompatible` there. This needs the FEC scope worked out without `SetNegotiationScope`
first, or that call moved after the check. Reset the audio and text send format on
renegotiation while there (1.4), since a re-INVITE that's now accepted from the supported list
can change the payload type. Tests: the reporter's three scenarios
(re-INVITE with opus only then the first offer again, SIP and `RTCPeerConnection`; the
strip-fb sequence). This is the first slice of the negotiator, written so step 2 can lift it.

**Step 1 – pin today's behaviour.** About 360 tests already cover negotiation (section 4), but
none of them stores a whole generated SDP, and a shared builder will change details no targeted
assert looks at (attribute order, `a=rtcp`, `a=ssrc`, `b=TIAS`, where `a=mid` and `a=extmap`
go). So: a golden test per offer in a corpus, for SIP (`RTPSession`) and WebRTC, recording the
`SetRemoteDescription` result, the answer normalised, and the agreed state (formats, event IDs,
directions, crypto mode). Plus sequences: offer, re-offer, re-offer; our offer then their
answer; hold and resume; a declined stream offered again. The pieces exist in
`test/unit/net/Helpers`: `SdpFixtures` (input SDPs), `SdpNormaliser` (whose header already
sketches a `GoldenOffers` class that was never written) and `PeerConnectionBuilder` /
`RtpSessionBuilder`.

The corpus: Chrome, Firefox and Safari offers; the #1789 repro SDPs; pjsip/MicroSIP (SAVP,
text), Asterisk and FreeSWITCH (telephone-event IDs), LiveKit SIP (an answer that leaves out a
line), Linphone with real-time text, T.38. Results that break a standard (1.6) are pinned as they
are and marked with the clause, so the step that fixes each flips it deliberately. The sequences
also check S13: no payload type number changes codec within a session. Fill the gaps the
existing tests leave on the way: signalling-state transitions and `WrongSdpTypeOfferAfterOffer`; `Error` and
`DataChannelTransportNotSupported`; `SIPUserAgent`'s 406 paths and re-INVITE handling;
`TextPeerConnection`'s `a=dcmap`; text through `RTCPeerConnection`; more than one m-line of a
kind; `OnRemoteDescriptionChanged` staying silent on a failure.

**Step 2 – negotiator in shadow mode.** Add `SdpNegotiator` and its result types, built from
the decision parts of `SetRemoteDescription`. `SetRemoteDescription` still does its own work, and
behind an internal switch that the test projects turn on, also runs the negotiator and checks
the two agree (formats, event IDs, directions, crypto choice, declines). Nothing changes for users; the golden tests and the
comparison show the negotiator is right before anything depends on it.

As built: `SdpNegotiator.Negotiate(type, remote, snapshot)` takes an `SdpNegotiationSnapshot`
(the session's settings and, per stream, copies of what it decides from) and returns an
`SdpNegotiationResult`, a failure or one `SdpMediaNegotiation` per audio, video and text m-line,
plus the streams an answer left out. Video FEC is negotiated on a copy of `RtpFecPayloadTypes`
(`Clone`) that comes back in the result with the new bindings recorded, so apply can take it
instead of recording them again. `SdpNegotiatorShadow` compares the result with what the session
did: the result, and per stream the MID, both tracks' formats and directions (and the direction
an answer narrowed from), telephone-event IDs, destinations, FEC, best-effort SDES's choice and
the keys taken or chosen, and the streams left out. The test projects turn it on with a module
initializer; the golden tests fail on a disagreement, and `SIPSORCERY_SDP_SHADOW_LOG` writes every
disagreement in a run to a file. Table tests for the negotiator alone are in
test/unit/net/SDP/Negotiation.

It follows the old code into its failures, including some step 3 should change rather than keep
(what step 3 did is at the end of each):

- **An SDES re-offer on the other suite fails.** Once keys are agreed, a re-offer is checked for
  new keys by dereferencing its crypto line for the suite agreed. A re-offer without one (new keys
  on the other of the two suites supported by default) fails with `Error`
  (`SrtpHandler.RemoteSecurityDescriptionUnchanged`). RFC 4568 section 7.1.4 lets a re-offer
  change keys; step 3 takes it as new keys. Golden: `Sip.Sequence.SdesReofferWithTheOtherSuite`.
  *Step 3: taken as new keys, and `CreateAnswer` answers with new keys of ours for that suite (it
  threw when the re-offer didn't have the line our keys answered).*
- **SDES answers** are matched on their first crypto line only, so one whose first line we can't
  use fails even if a later one would do (an answer should have only one, RFC 4568 section
  7.1.2). A crypto line in an answer to an offer of ours without any fails with `Error`
  (`SetupRemote` with no keys of ours) rather than `CryptoNegotiationFailed`. *Step 3: the first
  line is kept (an answer has one); the second is `CryptoNegotiationFailed`, as are keys that can't
  be used.*
- **A stream with no local track** gets telephone-event 101 in its remote track's formats: the
  `LocalTrack` setter adds it to the list the two tracks share. *Step 3: the two tracks have their
  own lists, and only the local one gets it.*
- No `c=` without rtcp-mux, or port 65535 without it, fails with `Error` (in 2.4 already). *Kept.*

**Step 3 – negotiate, then apply.** `SetRemoteDescription` becomes: snapshot, negotiate, return
on failure, apply (in the order in 2.1). The decision code in it is deleted. Split `SrtpHandler`
selection (SrtpHandler.cs:125–128) from `SetupRemote`'s install, and `RtpFecPayloadTypes`
validation from recording. Remote tracks are replaced per m-line instead of all cleared first.
Bug 1 is then fixed for every failure path: crypto, FEC, and a second stream failing after the
first was fine.

As built: `SetRemoteDescription` takes a snapshot, negotiates, returns the result of one that
fails, and otherwise calls `ApplyNegotiation`, which can't fail on anything the remote party sent.
Shadow mode is gone, with the decision code it compared against. Apply follows 2.1, except that
each stream's ULPFEC is switched on or off in the same pass as its formats, as before (only the
payload type bindings are adopted after), and the format-negotiated events come after
`RemoteDescription` is set, so a handler sees the new one. What moved into the negotiator so
apply can't fail:

- **SDES.** `SrtpHandler.TrySelectAnswerKeys` chooses an answer's keys and `CreateSessionContext`
  (now static) makes the contexts, both without changing anything; `AcceptRemoteOffer` and
  `AcceptRemoteAnswer` install. `SetupRemote` is the two together, as before.
- **FEC.** Bindings are checked and recorded on the snapshot's copy of `RtpFecPayloadTypes`, which
  apply adopts (`Adopt`) once the description is applied.
- **Destinations.** Null means the stream keeps its own, so applying can't put back a destination
  ICE changed after the snapshot.

Remote tracks are set per m-line, and only the streams no m-line is matched to lose theirs. Apply
checks each m-line's stream is still the one the snapshot had (an application adding a track at
the same moment), and returns `Error` before changing anything if not.

Two fixes went with it. `SIPUserAgent` applies the ACK's SDP as an answer (S9), which with SDES
completes the keys (as an offer they waited for an answer of ours that never came). And an SDES
re-offer may change suite (RFC 4568 section 7.1.4; above). The golden harness now checks every
description that fails leaves the streams as they were, down to the objects they hold (tracks,
format lists, SRTP handler and keys, security context, FEC encoder, RTCP session), for SIP and
WebRTC and for `SIPUserAgent`'s rejected re-INVITEs. On the code before this step that check
fails for a re-offer whose second line fails (`Sip.Sequence.ReofferFailsOnItsSecondLine`): both
streams' formats and remote tracks were replaced. New golden: that sequence and
`SipUserAgent.IncomingCallWithoutOffer`; changed: `Sip.Sequence.SdesReofferWithTheOtherSuite`.
Nothing else in the corpus changed.

**Step 4 – one builder, offers first.** Extract `SdpBuilder` and the two transport profiles
from `GetSessionDescription` and `createBaseSdp`, with the header-extension loop written once.
Offers and answers come out as they do today (the golden tests say so), except the WebRTC text
stream's m-line index. Local SDES keys and extension IDs are returned and installed by the
session.

As built: src/SIPSorcery/net/SDP/Builder. `SdpBuilder.BuildOffer` and `BuildAnswer` take an
`SdpBuildInput` (the session ID, the last remote description, and a copy of each stream with a
local track: formats, directions, SSRC and CNAME, bandwidth, port, SDES state, header extensions)
and an `ISdpTransportProfile`, and return an `SdpBuildResult`: the SDP, the SDES keys of ours to
set up per stream, and the ID and URI each local header extension has in it. The builder does the
m-line order and MIDs, the formats, direction and SSRC, the one header-extension function (offer
and answer alike, with the MID extension), and an answer's rejected lines for the offer's m-lines
nothing answers. `SipSdpProfile` has the c= line, each stream's port (0 for what it can't take),
`b=TIAS` and SDES; `WebRtcSdpProfile` the default candidate, rtcp-mux, ICE and DTLS attributes,
the data-channel line, BUNDLE, the candidates and the setup role. `GetSessionDescription`,
`createBaseSdp`, the four header-extension loops in `createOffer` and `createAnswer`, and the MID
extension helpers are gone. Each session prepares as before (FEC payload types for an offer,
directions, ICE gathering), copies its streams, builds, then installs: `RTPSession` the SDES keys
(`SetupLocal`, then the security context once both sides' keys are there), `RTCPeerConnection` the
header extension IDs on the tracks' extensions and its map of them. The `a=extmap` entries in the
SDP are copies with the chosen ID and URI, so the SDP is whole before anything is installed.

The builder is told whether it's making an offer or an answer instead of inferring it from
`RequireRenegotiation`. Every golden transcript is the same except the two WebRTC ones with real-
time text (`WebRtc.AudioTextOffer`, `WebRtc.AudioTextOfferToSessionWithoutText`): the text
stream answers on its own m-line with the offer's mid, where it had m-line 0 and mid "0" and the
offer's text line was rejected after (an S2 and two S5 conflicts gone from each). Otherwise
different only where nothing pinned the old output:

- `CreateAnswer` makes an answer when a track was added or removed between the remote offer and
  the answer (which sets `RequireRenegotiation`). It made an offer, which with SDES had a crypto
  line per suite instead of the one an answer has (RFC 4568 section 7.1.2), and left our keys
  waiting for an answer. Golden: `Sip.Sequence.SdesAnswerAfterAddingATrack`.
- An answer that can't have SDES keys (no suite in common) throws before any stream's keys are set
  up, where the streams before it had theirs set up.
- Each WebRTC m-line gets its own stream's header extensions. They were taken from the session's
  audio and video lists by position, which an audio or video stream with no local track and no
  open RTCP session (left out of the SDP) put out of step.

Table tests for the builder alone are in test/unit/net/SDP/Builder. SIP keeps no header extensions
or BUNDLE (open question 4).

**Step 5 – answers walk the offer, and SDP that breaks the rules is rejected.** `BuildAnswer`
per 2.2, for both profiles: one line per offer line, the offer's protocol, port 0 for rejections,
BUNDLE and mids per RFC 9143 and RFC 5888 (S2–S5). The parser records what it couldn't read and
such a description is rejected (S6); a WebRTC answer that doesn't match our offer is rejected
(S11). Flip the golden tests marked for these. Check against Chrome and Firefox (an
`RTCPeerConnection` example) and against a SIP phone with an `m=image` re-INVITE.

As built: `SdpBuilder.BuildAnswer` walks the offer's m-lines. An audio, video or text line is
answered from the stream the negotiator matched it to (the kind's n-th stream) unless the
negotiation rejected it; any other line goes to the profile's `AnswerOtherMedia` (the WebRTC data
channel; nothing for SIP); a line neither answers is rejected: port 0, the offer's media type and
protocol, its first format with its rtpmap, its MID, and a c= line if the SDP has none. (It had the
offer's whole format list, with nothing to say what the formats were, until December 2026.) Each line takes the offer's
position, so the answer has the offer's m-lines in its order (S2). `SDP.AddRejectedMedia`, the
patch after the answer, is gone.

The negotiator rejects a remote offer's audio, video or text m-line it can't take, for no format
in common or SDES it can't meet, rather than failing the offer (S3):
`SdpMediaNegotiation.Rejected` and `RejectReason`. The session leaves that stream inactive with
its RTCP closed and its formats kept for a later offer, and logs a warning; the answer has port 0.
Which rules apply comes from `SdpNegotiationSnapshot.IsWebRtc`, which `RTCPeerConnection` sets:

- **SIP:** an offer none of whose m-lines can be taken still fails, so `SIPUserAgent` answers
  it with an error (the 488 of S8 is step 6) and a re-INVITE leaves the call as it was. An
  `RTP/SAVP` m-line with `a=crypto` to a session without SDES is rejected (S14), where it was
  answered as `RTP/AVP`; with mandatory SDES a plain `RTP/AVP` m-line beside a secure one is
  rejected, where the whole offer failed.
- **WebRTC:** an offer is answered however many m-lines are rejected (RFC 9429 §5.3.1), even all
  of them. The answer has the offer's protocol on each m-line (S4). Its BUNDLE group has the
  accepted m-lines of the offer's group in the offer's order; there's none if the offer had none
  or one of its m-lines has no MID (S5). An offerer-tagged audio, video or text m-line rejected
  for want of a codec rejects every m-line in the group (RFC 9429 §5.3.1), the data channel too;
  a tag rejected for another reason, a media type we don't know, passes to the next (RFC 9143
  §7.3.1). Candidates go on the BUNDLE-tag m-line and on accepted m-lines outside the group. The
  data channel answers the first application m-line on `UDP/DTLS/SCTP` or `DTLS/SCTP`, with its
  protocol; a second one, or SCTP over plain UDP, is rejected.

A remote answer with no format in common still fails: it doesn't answer our offer.

An m-line the offer declines with port 0 is answered with the same rejected line, port 0 and the
offer's first format (RFC 3264 §8.2). For SIP that only changes its shape: it had our formats, a
direction and an SSRC. A WebRTC session took no port-0 line as declined, since in a BUNDLE
session port 0 can mean bundle-only, and answered a stream the offer had removed with port 9 and
`a=inactive`. Now port 0 on an m-line outside the description's BUNDLE group is declined (RFC 9143
§7.5.3) and one inside it is still bundle-only, for offers and answers alike; a remote answer's
declined line no longer has its formats checked.

The parser records on `SDP.Unreadable` what it couldn't read: an m-line that doesn't parse, and on
an RTP m-line or an `a=rtpmap`, a payload type that isn't a number from 0 to 127. Both sessions'
`SetRemoteDescription`, and both of `RTCPeerConnection`'s, return the new `MalformedDescription`
for such a description and change nothing (S6). #1996 set a description with `a=rtpmap:128`
without that format; it's now rejected. Formats on a non-RTP m-line (T.38's `t38`, a data
channel's `webrtc-datachannel`) aren't payload types and aren't checked.

`RTCPeerConnection.setRemoteDescription` checks an answer to its offer with
`SdpNegotiator.CheckAnswerMatchesOffer` before anything else is applied: the same number of
m-lines, each with the offer's media type and protocol, and on an accepted m-line no RTCP feedback
type the offer's format didn't have. One that doesn't match returns the new
`AnswerDoesNotMatchOffer` (S11). A protocol that differs only in the feedback profile's F is the
exception: accepted, and logged as a warning (2.2). New formats and header extensions in an answer are allowed. The
check needs our offer as the local description, which `SIPUserAgent`'s path through
`IMediaSession.CreateOffer` never sets, so that path isn't checked until step 7's signalling.

Of an offer's `telephone-event` formats, the answer takes the one at the clock rate of the first
codec agreed, since events use the audio's timestamps (S16): Chrome's, Safari's and FreeSWITCH's
offers list 48 kHz before 8 kHz.

Golden transcripts: every S2 to S6, S11, S14 and S16 mark is gone, and none is new. What changed
besides the marks: the browser answers have `UDP/TLS/RTP/SAVPF`, and the 8 kHz `telephone-event`;
the Opus-only offers that failed with `AudioIncompatible` are answered with their audio rejected,
the BUNDLE one with its video too; `Issue1789BadPort` is `MalformedDescription`;
`PjsipSavpOfferToPlainSession` is `CryptoNegotiationFailed` (its only m-line is rejected, so the
offer fails); `OurOfferAnswerBreaksOffer` and `OurOfferAnswerLeavesOutVideo` are
`AnswerDoesNotMatchOffer`; the SIP answers to a declined m-line have the rejected shape, and the
WebRTC answer to `WebRtc.Sequence.DeclinedVideoOfferedAgain`'s port-0 re-offer has port 0. The
harness gained two checks, an m-line offered with port 0 and answered with a port, and a BUNDLE
group whose rejected RTP tag leaves others accepted; each marks a golden when its fix is taken out. The
marks left are S1 (a remote offer in `have-local-offer`), S8, S10 and S15, for steps 6 and 7.

Not done here, for step 6: `RTCPeerConnection` still starts SCTP when its answer rejected the data
channel m-line, and its `DataChannelTransportNotSupported` check never fires (it counts formats an
application m-line doesn't have). Not checked against a browser or a SIP phone: this was built
and tested without either, so the interop check above is still to do.

**Step 6 – WebRTC checks first, and the callers.** `RTCPeerConnection.setRemoteDescription`
runs every check before the negotiator and applies nothing on a failure. The
`SetRemoteDescription(SdpType, SDP)` override stops turning the SDP into a string and parsing it
again. The callers in 1.5 are fixed: `SIPUserAgent` rejects an offer it can't take with 488
and a Warning (304 or 305) instead of 406 (S8) and logs a failed answer to its re-INVITE;
`WebRTCWebSocketClient` stops after a failed set. (The ACK's SDP as an answer, S9, went in with
step 3.)

As built: `RTCPeerConnection`'s two ways in share one method: `setRemoteDescription` parses the
string, and `SetRemoteDescription(SdpType, SDP)`, the one `SIPUserAgent` uses, takes the SDP as it
is (a null one returns `NoRemoteMedia`, where it threw). Before anything is applied it checks, in
order: SDP the parser couldn't read (`MalformedDescription`), an offer in `have-local-offer`
(`WrongSdpTypeOfferAfterOffer`), the DTLS fingerprints, an answer against our offer (S11), and an
answer's data channel on a transport we don't have (`DataChannelTransportNotSupported`, which now
fires; an offer's is rejected in the answer, as in step 5). `remoteDescription` and the remote
header extension IDs are set from a new hook, `RTPSession.OnRemoteDescriptionApplied`, called once
the base session has applied the description and before it raises `OnRemoteDescriptionChanged`.
So a description that fails leaves both as they were (S1), and a handler of the event can answer.

A DTLS fingerprint has to be hex bytes separated by colons, `2UHEX *(":" 2UHEX)` in either case
(RFC 8122 §5). `RTCDtlsFingerprint.TryParse` checks it, and a description with one that isn't is
`MalformedDescription` (S15); a hash function we don't have is still
`DtlsFingerprintDigestNotSupported`.

The data channel m-line is one rule, `WebRtcSdpProfile.GetDataChannel`: the first application
m-line on `UDP/DTLS/SCTP` or `DTLS/SCTP` that isn't declined (port 0 outside the BUNDLE group).
The answer takes that line and rejects the others, so a declined one is answered with port 0
where it used to be taken. SCTP isn't started while the remote description has application
m-lines but takes none of them, as for an SCTP port of 0, and an association that's up is
closed; a description with no application m-line leaves SCTP as it was. `SdpBuilder.BuildOffer`
and the BUNDLE rejection find the remote description's m-lines by position, not `MLineIndex`, since
an SDP built in code and passed in as it is needn't number them.

`SIPUserAgent` answers an INVITE or re-INVITE whose offer it can't take with 488 and a Warning
(S8): the RFC 3261 §20.43 code for the result (304 media type, 305 media format, 302 transport,
306 attribute, 307 SDP it couldn't read, 399 for the rest), our host and port from the request
URI, and the result's name, as in `Warning: 305 192.168.0.1:5060 "Incompatible media format:
AudioIncompatible"`. The re-INVITE handler's other two 406s went too: one it can't answer during
a transfer is a 488, and one the media session threw on is a 500, which fails only the re-INVITE
(RFC 3261 §14.1). A 200 to our re-INVITE whose answer can't be used is logged and leaves the
session, and the dialogue's remote SDP, as they were. `WebRTCWebSocketClient` sends no answer to
an offer it couldn't set.

Golden transcripts: the S1, S8 and S15 marks are gone, and none is new.
`TheirOfferWhileOursOutstanding` keeps no remote description from the offer it refused;
`ChromeAudioVideoWebRtcOfferBadFingerprint` is `MalformedDescription`; the SIP rejections are 488
with their Warning. The marks left are S10's, for step 7.

Not done here: a re-INVITE without SDP is still rejected, now with 488 and 399, where RFC 3261
§14.2 has the UAS make an offer in its 2xx (a TODO in `SIPUserAgent`). Not checked against a
browser or a SIP phone, like step 5.

**Step 7 – WebRTC signalling per the W3C API (S10).** `signalingState` starts at `stable`.
Every description type is checked against the state (RFC 9429 §5.6), `pranswer` included, and
the wrong one fails without changing anything. `rollback` works, and a remote offer while ours
is outstanding rolls ours back first (W3C §4.4.2) instead of returning
`WrongSdpTypeOfferAfterOffer`. `setLocalDescription` refuses SDP that isn't the last one
created (`InvalidModificationError` in the W3C API; a result here). `pendingLocalDescription`,
`currentLocalDescription` and the remote pair are kept as W3C defines them. The negotiator's
explicit offer/answer state (steps 3 and 4) is what makes this small: the pending description is the
state the next answer is negotiated against.

As built: `signalingState` starts at `stable` and `close` sets `closed`, with no event (W3C §4.4.1.3).
The descriptions are kept as W3C §4.4.1 has them: an offer or provisional answer is pending until the
exchange completes, an answer makes both sides current, and `localDescription` and
`remoteDescription` are the pending one if there is one, else the current one. Every description
is checked against the state first, and one the state doesn't allow is `WrongSignalingState`,
which changes nothing: a local offer in `stable` or `have-local-offer`, a local answer or `pranswer`
in `have-remote-offer` or `have-local-pranswer`; a remote offer in `stable`, `have-remote-offer` or
`have-local-offer`, a remote answer or `pranswer` in `have-local-offer` or `have-remote-pranswer`;
nothing once closed. `onsignalingstatechange` fires only when the state changes.

`setLocalDescription` returns `Task<SetDescriptionResultEnum>`, here and on `IRTCPeerConnection`
(source compatible, binary breaking: applications built against an earlier package must be
recompiled). Package validation's entries for it are in `src/SIPSorcery/CompatibilitySuppressions.xml`,
to go once the baseline is a release that has the change. An offer has to be the SDP `createOffer` last returned, and an
answer or provisional answer the SDP `createAnswer` last returned; anything else is
`LocalDescriptionModified` (W3C §4.4.2, `InvalidModificationError`). An empty SDP stands for a new
offer or answer, and a null description for whichever the state calls for. A local offer takes the
controlling ICE role, as before.

A rollback, set as either description, withdraws our outstanding offer: back to `stable` and the
descriptions of the last exchange. Our offer isn't applied to anything until its answer is, so
there's nothing else to undo, except the controlling ICE role when it was the first offer. A
remote offer in `have-local-offer` does that rollback first and is then taken (W3C §4.4.2); the
rollback happens only once the offer is known to be good, and its change to `stable` is raised after
the offer is applied, just before the change to `have-remote-offer`, so a handler that throws can't
stop the apply half way. A rollback of a remote offer is
`RemoteOfferRollbackNotSupported`: a remote offer is applied to the session when it's set, so the
offer stays, to be answered. A rollback with no offer outstanding is `WrongSignalingState`.
`WrongSdpTypeOfferAfterOffer` is no longer returned.

A remote `pranswer` is negotiated and applied as an answer, and checked against our offer (S11),
which stays pending under it; the final answer completes the exchange. The SIP side uses that for
early media (RFC 9429 §4.1.10.1), through three internal hooks on `RTPSession` that
`RTCPeerConnection` overrides: `SIPUserAgent` sets a 18x's SDP with `SetRemoteProvisionalAnswer`
(an answer for `RTPSession`, a `pranswer` for a peer connection), a 2xx without SDP after early
media calls `ConfirmProvisionalAnswer`, and a re-INVITE that fails, or whose answer can't be used,
calls `RollbackLocalOffer` (RFC 3261 §14.1). The `IMediaSession` `CreateOffer` and `CreateAnswer`
of a peer connection set what they create as the local description where the state allows, so
SIP's answers are checked against SIP's offers; with no remote offer outstanding, as when a
transfer answers the old call's re-INVITE, the answer is only created.

The WebSocket signalling peers send ICE candidates once there's a remote description, since
`stable` no longer means one has been exchanged. The Janus example sets the offer `createOffer`
returned instead of a re-serialised copy.

Golden transcripts: every WebRTC one starts in `stable` and shows the pending and current
descriptions. `AnswerWithoutOffer` is `WrongSignalingState`; in `TheirOfferWhileOursOutstanding`
their offer rolls ours back and is answered, and the answer to our withdrawn offer is
`WrongSignalingState`. Three sequences are new: `OurOfferProvisionalAnswer`, `OurOfferRolledBack`
and `TheirOfferRolledBack`. The harness checks the state for every remote description, the pending
and current descriptions after every step, and a failed rollback for changes. No marks are left
for S10.

Not done here: a rollback of a remote offer (it would mean undoing what applying it did to the
streams, SRTP and RTCP); `createAnswer` isn't checked against the state, so SIP can still create an
answer with no offer outstanding; the final answer after a provisional one is negotiated against
the capabilities the provisional one left, as SIP's two answers were. Not checked against a browser
or a SIP phone.

**Step 8 – clean-up.** Remove what's left of the old paths, replace the `RequireRenegotiation`
inference with explicit offer/answer state, update the XML docs and this plan.

As built: step 4 had already stopped the builder inferring an offer from `RequireRenegotiation`.
What was left of that inference is gone:

- `RTPSession.CreateOffer` no longer sets `RequireRenegotiation`, which it did to mark the offer
  for the builder. The flag is the negotiation-needed flag and nothing more: set when a track is
  added or removed, cleared when a remote description is set. A SIP session that re-offers with
  nothing changed now reads false until the answer, where it read true. `RTCPeerConnection` raises
  `onnegotiationneeded` from it as before; it never went through `RTPSession.CreateOffer`.
- `SIPUserAgent.Answer`, for an INVITE without an offer, remembers that its 2xx carried ours and
  takes the ACK's SDP as the answer on that (RFC 3261 section 13.2.1). It inferred it from the
  media session having no remote description, which a media session from an earlier call has.
- `RTPSession.CreateAnswer` looks up the stream for each of the offer's m-lines instead of calling
  `GetOrCreateAudioStream`/`Video`/`Text`: setting the offer made them, so only apply makes streams
  (2.5).

The XML docs say what the code now does: `IMediaSession.CreateOffer` and `CreateAnswer` no longer
claim to change nothing (an offer puts inactive tracks back to their default direction, sets up
SDES keys and, on a peer connection, the local description); `RemoteDescription` is the last
remote description set, offer or answer; `RequireRenegotiation`, `OnRemoteDescriptionChanged` and
`setRemoteDescription` say what they do and when; the negotiator and builder no longer point at
steps. 1.6 marks S7, S12 and S13 done: step 0 resets every stream's send format, and the golden
harness checks S12 and S13 on every sequence, with no marks. Nothing in the library was left
without a caller. Golden transcripts are unchanged: they show `RequireRenegotiation` at the start
and after each remote description, never straight after an offer.

**After the refactor.** What the steps left, each its own change:

- A re-INVITE without SDP is rejected with 488, where RFC 3261 section 14.2 says to answer with an
  offer in the 2xx (step 6).
- Rolling back a remote offer returns `RemoteOfferRollbackNotSupported`: it would mean undoing
  what applying it did to the streams, SRTP and RTCP (step 7).
- `createAnswer` isn't checked against the signalling state, and the final answer after a
  provisional one is negotiated against what the provisional one left (step 7).
- `onnegotiationneeded`: a track added while an offer is outstanding sets the flag, the answer
  clears it, and the event never fires for the track; the W3C API checks again on the way
  back to stable (from reading).
- The immutable per-stream agreed state of 2.1, which would close the window the receive thread
  can see a stream half applied in (section 5, "Threads").
- Re-offers offering every supported format again (open question 1). Codec preferences bring back the
  codecs they name; without them a re-offer still has only what the last exchange agreed, so a far end
  answering a SIPSorcery re-offer can't switch to a codec that exchange left out.
- H.264 in packetization mode 0 isn't sent: it would need an encoder that keeps every NAL unit to
  one packet, which SIPSorcery doesn't control, so mode 0 formats aren't agreed (S18).
- H.265 configurations compare interop-constraints and profile-compatibility-indicator too, as
  RFC 7798 §7.2.2 lists them; libwebrtc compares profile, tier and tx-mode only. No browser
  offers the two, but a SIP phone's offer with them would need ours to say the same (S18).
- None of steps 5 to 7 has been tried against a browser or a SIP phone.

Done since: `RTCPeerConnection`'s `createOffer` and `createAnswer` change nothing (RFC 9429 sections
4.1.8 and 4.1.9). What they used to change, a track's direction, its video FEC payload types, its
header extension IDs and the inactive track a stream with only a remote track gets, is kept with
the offer or answer and made in `setLocalDescription`. `IMediaSession`'s `CreateOffer` and
`CreateAnswer` now change nothing either: `RTPSession` keeps what they work out the same way, and the
new `IMediaSession.SetLocalDescription` makes the SDP the session's own, which `SIPUserAgent` calls
just before it sends an offer or answer. A remote answer to an offer created but never set is
refused (`WrongSignalingState`), so code written for create-and-apply fails visibly.

Also since (S17): our answers and offers carry our own fmtp where a codec's fmtp is each side's
own declaration (Opus, VP8, AV1, telephone-event), with the offer's payload types; what we send,
and the formats-negotiated events, follow the remote party's. H.264, H.265 and VP9 answers have the
offer's configuration with our own level and parameters, and our offers after their answer have ours.

Also since (S18): an offered or answered H.264, H.265 or VP9 format is agreed only if a format of
ours covers its configuration (2.3): an H.264 profile we didn't declare is left out of the answer,
Baseline and Constrained Baseline covering each other, and so is H.264 in packetization mode 0,
which SIPSorcery can't send. Our offers say `packetization-mode=1` for an H.264 format of ours
without it. The golden transcripts show Chrome's whole H.264 list, Safari's Constrained High and
Firefox's mode 0 format answered by sessions declaring Constrained Baseline, Constrained High, or
`packetization-mode=1` alone, and a SIP phone offering only mode 0; the harness marks an offer or
answer of ours with H.264 in another mode than 1.

Also since (codec preferences): `RTCPeerConnection.getTransceivers` and `RTCRtpTransceiver.setCodecPreferences`
(W3C WebRTC section 5.4), with codecs named by `RTCRtpCodec` and checked against the local track's supported
formats. Preferences choose and order an offer's codecs, including ones the last exchange left out (RFC 9429
sections 5.2.1 and 5.2.2), and a remote offer's codecs for the answer, in their order whatever the offer's,
rejecting the m-line if none is left (section 5.3.1). Set before the remote offer they apply as it's set; set
after it, `createAnswer` chooses again from what the offer agreed and `setLocalDescription` applies it: the
formats, what's sent, the codec ULPFEC protects and the formats-negotiated events. They govern audio and video
codecs only: RED, ULPFEC, telephone-event and comfort noise follow the track's own settings, and rtx its codec.
Two deviations: preferences set after the offer that leave none of its codecs give an answer with all of them
and a warning, since the offer was applied accepting the line, and a codec the preferences in force when the
offer was set left out can't come back in that answer. A remote answer's formats now keep the answer's order
(S19), so we send its first.
A preference takes the formats of its own media format configuration where there are any, and otherwise
those its format covers (issue #675). That only matters for H.264, where Baseline and Constrained Baseline cover
each other: a preference for Constrained Baseline takes only an offer's Constrained Baseline formats from an
offer with both, as libwebrtc, which tells the profiles apart, does, so an application can answer with exactly
one H.264 format; from an offer with only Baseline it still takes that. Without preferences an answer still has
every offered format we support (RFC 9429 section 5.3.1).

Also since (the browser interop tests, `test/browser`): an offer gave a local track any exchange left
inactive its default direction, including one the application had set inactive with
`SetMediaStreamStatus` to hold the call, so the hold was offered sendrecv (RFC 3264 section 8.4).
A track now keeps the direction the application last set, and an offer gives a track an exchange left
inactive that direction, or its default if the application set none (RFC 9429 section 4.2.3: the
offer has the transceiver's direction, "even for re-offers"). Answers do the same, in the negotiator
and `createAnswer`: the offered direction with the application's (RFC 9429 section 5.3.1), so a far
end's re-offer no longer takes a call the application holds off hold. A peer connection's
`removeTrack` leaves the m-line the direction it had without sending, recvonly for a sendrecv one
(RFC 9429 section 4.1.3, W3C WebRTC), where it was offered inactive; for SIP, removing a track still
declines its stream with port 0 (RFC 3264 section 8.2).

Also since: a track an answer narrowed (recvonly, answering a sendonly hold) was offered narrowed. Offers
now have the direction the track had before any answer narrowed it, so a UA held by the far end offers
sendrecv (RFC 9429 section 4.2.3; RFC 6337 section 5.3: a UA that didn't start the hold offers sendrecv).
The far end's answer to our offer now narrows the track too, reversed, which says whether we send (RFC
3264 section 7; RFC 9429 section 4.2.5), where it used to leave the track as offered. A narrowed track
doesn't widen when our offer is set, and `SetMediaStreamStatus` sends at once only as far as the far
end's last description allows, so nothing is sent into a hold before an answer lifts it, or if the
offer fails. `SIPUserAgent` offers sendrecv while only the far end holds (sendonly while it holds,
inactive while both do, RFC 3264 section 8.4). It answers a re-INVITE from that direction and lets the
media session narrow it, so its other re-INVITEs (`AddVideo`, say) offer it too, and `PutOnHold` and
`TakeOffHold` set it on every stream with a local track, so taking a hold off after an inactive answer
offers sendrecv again.

## 4. Testing

What there is today, in `test/unit/net` unless marked:

| Area | Files (tests) |
|---|---|
| SIP offer/answer, codecs, telephone-event, directions, renegotiation, `c=` | `RTP/RTPSession*UnitTest.cs`: CodecMatching (17), SetRemoteDescriptionValidation (17), RenegotiationAdvanced (15), RtcpLifecycle (13), CreateOffer (12), AnswerDirection (11), CreateAnswer (10), ConnectionAddress (8), Renegotiation (2), plus RTPSessionUnitTest (17) |
| SDES | `RTPSessionSdesBestEffortUnitTest` (20), `RTPSessionSdesCryptoNegotiationUnitTest` (12) |
| FEC and rtcp-fb | `RTP/FEC/UlpfecTrackNegotiationUnitTest` (32), UlpfecNegotiation (4), UlpfecWebRtcEndToEnd (2), `SDP/SDPRtcpFeedbackUnitTest` (10) |
| WebRTC | `WebRTC/RTCPeerConnection*UnitTest.cs`: BundleAndMid (16), CreateOffer (13), CreateAnswer (13), DtlsFingerprint (12), MidHeaderExtension (11), HeaderExtension (9), DefaultCandidate (8), DtlsTransportTiming (7), EndOfCandidates (6), BundleIceCandidate (5), Renegotiation, IceRestart, DtlsSetupRole, DataChannelNegotiation (4 each), SctpPort (3), Answer (1) |
| SIP user agent | `test/unit/app/SIPUserAgents/SIPUserAgentMediaDirectionUnitTest` (5); integration `app/SIPUserAgentUnitTest` (~12 on SDP) |
| `IMediaSession` overloads on `RTCPeerConnection` | integration `net/WebRTC/RTCPeerConnectionUnitTest` (~11 on SDP) only |

About 360 in all, plus ~126 parser and serialiser tests in `SDP/`. #1996 added more on remote
SDP that can't be used: `test/unit/app/SIPUserAgents/SIPUserAgentRemoteSdpUnitTest.cs`,
`SDP/SDPParsingRegressionUnitTest.cs`, `WebRTC/RTCPeerConnectionRemoteSdpUnitTest.cs`. They
check specific lines and results; none snapshots a whole SDP.

- **Golden corpus** (step 1), one data-driven test per offer and per sequence, run for both
  classes. Each step after 1 runs it; a change to a golden file is a reviewed change. It's in
  `test/unit/net/SDP/Golden`: the corpus in `SdpCorpus.cs` (with `SdpFixtures`), the
  transcripts in `Expected/`, written from the code with `SIPSORCERY_UPDATE_SDP_GOLDEN=1`. Each
  transcript marks the conflicts it shows with their S-number, so a step that fixes one changes
  those lines on purpose.
- **Properties over the corpus**: an answer has as many m-lines as the offer, in the same
  order, with the same media types; a failed `SetRemoteDescription` leaves a snapshot of the
  session equal to the one before (checked for every failure since step 3, `SessionState` in the
  golden harness); negotiating the same offer twice gives the same answer.
- **The negotiator alone**: table tests, SDP in and result out, no sockets.
- **Interop by hand** at steps 3 and 5: browser examples against Chrome and Firefox, and SIP
  calls with re-INVITEs (hold, codec change, rejected codec, T.38) against a softphone and an
  Asterisk or FreeSWITCH.

## 5. Risks

- **Regressions in behaviour fixed this year.** The [appendix](#appendix-behaviours-to-keep)
  lists them; the golden corpus has to cover each before step 2.
- **SRTP and FEC state.** Both validate and install in the same calls today. Splitting them is
  the riskiest part of step 3: a mistake breaks encryption or FEC for a whole call, not one
  m-line. For an incoming offer the SDES keys are only completed when the answer is built, so
  the split runs across `SetRemoteDescription` and `CreateAnswer`.
- **Threads.** Nothing orders `SetRemoteDescription` against the send and receive threads
  today; they see each change as it's made. Moving the changes into one apply step makes that
  window shorter but doesn't close it. The immutable per-stream state in 2.1 would; without it,
  the apply order has to be chosen with the receive path in mind (this wasn't audited in full).
- **Overrides outside this repository.** `SetRemoteDescription`, `CreateOffer`, `CreateAnswer`
  and `GetOrCreateAudioStream`/`Video`/`Text` are virtual and public or protected. Nothing here
  overrides them except `RTCPeerConnection` and `TextPeerConnection` (2.5), but applications
  may. They'll see the same calls, at different points relative to the session's state.
- **Concurrent work.** Fixes keep landing in these files (39 commits since September). Steps 2–7
  are each big enough to conflict; land them quickly one after another, and rebase other SDP
  fixes onto them rather than the other way round.
- **Applications and peers that rely on non-conforming behaviour.** By the rule in 1.6 the
  standard wins, so this is a matter of telling people, not of keeping the old behaviour. Each of
  S1–S16 goes in the release notes of the version that changes it, with the clause and what to
  do instead: make a new offer to add a stream, expect 488 rather than 406, expect a remote offer
  to roll ours back rather than `WrongSdpTypeOfferAfterOffer`, pass `setLocalDescription` the SDP
  `createOffer` or `createAnswer` returned, send well-formed SDP. Peers that sent
  malformed SDP or mismatched answers and got away with it will now fail; the golden corpus
  should include real-world SDP from the peers we know of, to find any before users do.

## 6. Open questions

1. **Re-offers:** keep offering only the agreed formats (today), or offer every supported
   format again? RFC 3264 §8.3.2 allows both ("MAY include new formats, and MAY remove
   formats"), so the rule in 1.6 doesn't decide it. Offering them all again is what browsers do
   and what would let a later exchange get back a codec or feedback type that an earlier one
   dropped; it needs the payload type rule (S13) and, for WebRTC, the ordering rule of RFC 9429
   §5.2.2. Suggest: yes, but as its own change after step 5, not inside the refactor.
2. **Tolerances kept on the SIP side**, where no standard puts a MUST on the receiver: an
   answer that leaves out an m-line taken as declined (#1923, for LiveKit), and a port-0 answer
   line with formats that have no rtpmap (#1898; RFC 3264 §6 says such formats "are ignored"
   anyway). Suggest keeping both, as listed tolerances. Drop the first if you'd rather be strict
   both ways.
3. **Make the negotiator public later?** It would let applications negotiate SDP without a
   session (a B2BUA, a test tool). Suggest internal until it has settled.
4. **SIP header extensions and BUNDLE:** once the builder is shared, SIP could offer them. Out of
   scope here.

Decided by the rule in 1.6, and no longer open: a description with a line that doesn't parse is
rejected whole (RFC 9429 §5.8), not kept with a placeholder line. Because a failure now changes
nothing (S1), rejecting a re-INVITE or re-offer leaves the call as it was.

## Appendix: behaviours to keep

Fixed in this code since June 2026. The golden corpus (step 1) needs a case for each before
step 2 starts; most already have targeted tests (section 4). They're kept as they are unless one
conflicts with a standard (1.6). None does. The one that needed checking, the telephone-event
format kept in an answer to an offer that had none (RTPSession.cs:1484–1490), is allowed: an
answer "MAY indicate additional media formats, not listed in the corresponding stream in the
offer" (RFC 3264 §6.1; RFC 9429 §5.3.1 the same, as long as one offered format is in it).

**SIP and RTP offer/answer**
- Answer direction follows RFC 3264 6.1, and the narrowed direction is remembered for the next
  offer (5ffe9076d, #1918).
- An inactive offer is answered on the media port, not port 0 (a874cebdf, #1968).
- An answer declining a stream with port 0 is accepted, with no codec match on that line
  (eb7b3a724, #1898).
- An m-line left out of an answer is taken as declined (1ea0717d1, #1923).
- New m-lines are appended, keeping the order when real-time text is added (7055c3b10, #1878).
- DTMF is received on the telephone-event payload ID we offered (8f72943c1, #1926).
- `c=` address precedence; no default telephone-event with `NoDtmfSupport` or a clashing
  payload ID; unknown `extmap` lines kept; the o= version only goes up when the SDP changes
  (e8c4f6433, #1994, issue 1630).
- No RTCP for streams that weren't negotiated (b293c065d, #1885).
- One shared CNAME in `a=ssrc` (63b5ef9f0, #1866).
- The answer option to wait for ICE gathering (33f82915e, #1665).

**SDES**
- Best-effort SDES (dad727f63, #1906).
- Rekeying when the offer's keys change, e.g. INVITE with Replaces (a80aac94d, #1909).
- Declined streams need no keys (2022428ca, #1925).
- Packets that arrive before the secure context is ready are buffered (028070102 #1832,
  c6fe201d9 #1830).

**FEC and RTCP feedback**
- RED/ULPFEC negotiation (928e3aa39, #1853).
- Video rtcp-fb: `nack pli`, `ccm fir`, `transport-cc` (6b2ede90a, #1883).
- Generic NACK offered, and used only when negotiated (9d7a6b48c, #1899).

**WebRTC: ICE and BUNDLE**
- Candidates on the BUNDLE-tag m-line (c85bbcacd, #1865).
- A real candidate as the default destination, and candidates on every m-line when not
  bundled (b12e69368, #1908).
- The BUNDLE payload type collision warning (fb06cd9fa, #1953).
- ICE restart on new remote credentials (99c7debca, #1983).
- End-of-candidates, in the SDP and trickled (3f493a138 #1987, 605200538 #1947).

**DTLS**
- Fingerprint checks (ef0fd2272, #1786).
- `setup:actpass` in re-offers, and the roles kept (199519b39, #1984).
- When the DTLS transport is created (cc1d90ad8, #1833).

**Header extensions**
- Re-offers reuse extension IDs (358415820, #1747).
- The MID header extension, negotiated, sent and routed by (6f08184c6, #1988).

**SCTP**
- sctp-port 0 (abaa0a1d6, #1989), max-message-size (dee54c246, #1948), PR-SCTP (6c9c0fea8,
  #1955).

**SDP parsing and serialising** (the negotiator and builder use these, they don't change them)
- The m-line's format order kept (5a2ff4c9c, #1917); the serialiser rewrite (558ecae0c, #1798);
  the span-based parser (6381ebc18, #1804).

**General**
- A remote description that can't be used is a result, never an exception that reaches the
  application or ends the process; m-lines of unknown types are kept and rejected in answers
  (d3f0fec05, #1996).
