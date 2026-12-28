# Browser interop tests

Tests of SIPSorcery's `RTCPeerConnection` against real browsers: SDP offer/answer,
renegotiation, glare, ICE, partially reliable data channels and a large data channel
transfer. Each test runs the same scenario with a SIPSorcery peer connection on one side and a
browser's on the other, usually once with each side making the offer.

They're not unit or integration tests and don't run with them: they need a browser installed.
CI runs them in [browser-interop.yml](../../.github/workflows/browser-interop.yml), one job per
browser, Safari's only on master and from "Run workflow".

## How they work

- **The test controls both peers.** It creates a SIPSorcery `RTCPeerConnection` in-process and
  drives the browser's through WebDriver (Selenium), calling functions on a small page,
  [wwwroot/harness.html](wwwroot/harness.html), that wraps the browser's `RTCPeerConnection`.
- **The test is the signalling.** It carries each description and candidate from one side to
  the other itself ([Signalling.cs](Harness/Signalling.cs)), so every step of an exchange happens
  in the order the test says: what glare and rollback tests need.
- **No camera or microphone.** The page's audio is a Web Audio oscillator and its video a
  canvas, so there are no permission prompts or fake-device flags, which Safari doesn't have.
  Firefox alone holds a fake microphone it doesn't send, for its ICE candidates (see below).
  SIPSorcery sends placeholder payloads in the negotiated format: the browser counts the packets
  but isn't expected to decode them. All but the VP8 and AV1 codec tests are about SDP and ICE, not codecs.
- **The checks read the SDP text** ([SdpView.cs](Harness/SdpView.cs)), not SIPSorcery's parser:
  the library's output isn't judged by its own reading of it. Media checks use RTP packet
  counts on both sides (the browser's from `getStats`).
- **Browsers keep their default WebRTC behaviour**, host candidates hidden behind mDNS names
  included, since that's what SIPSorcery meets in the field. Firefox is the exception: with the
  microphone open it gives its host addresses as they are, as it does on any call.
- One browser serves the whole run, with the page loaded afresh for each test, except Safari,
  which gets a new browser for each test (see below).

Each test writes both sides' descriptions and events to its output, so a failure in CI can be
read from the `.trx` the job uploads.

## Running them

```powershell
dotnet test test/browser/SIPSorcery.BrowserTests.csproj
```

| Variable | |
|---|---|
| `SIPSORCERY_BROWSER` | `chrome` (default), `edge`, `firefox` or `safari`. |
| `SIPSORCERY_BROWSER_HEADLESS` | `0` to watch the browser. Safari is never headless. |
| `SIPSORCERY_BROWSER_ARGS` | Extra command line arguments for the browser, space separated. |
| `SIPSORCERY_BROWSER_PER_TEST` | `1` for a new browser for each test, `0` for one for the whole run. Safari defaults to `1`. |
| `SIPSORCERY_BROWSER_TEST_LOG` | Serilog level for each test's output, which carries SIPSorcery's own log (ICE checks and all) as well as the harness's descriptions and events: `Debug` (default), `Information`, `Verbose`. |

Selenium Manager finds the browser's driver, or downloads it. Safari needs remote automation
turned on once, with `safaridriver --enable` (sudo on a CI runner), and a desktop session.

## What they cover

| File | Scenarios |
|---|---|
| [OfferAnswerTests](OfferAnswerTests.cs) | Audio; audio, video and a data channel bundled; a data channel alone; video with no codec in common rejected with port 0; the browser's audio and video offer answered by SIPSorcery with only audio, video recvonly with `ontrack` raised and the browser's video received; the browser closing, whose SCTP ABORT closes SIPSorcery's data channel with an `sctp-failure` error. |
| [RenegotiationTests](RenegotiationTests.cs) | Video added to an audio call; video added by the browser alone, which SIPSorcery answers recvonly, raising `ontrack`, and receives; a data channel added to an audio call, and one from each side with the browser re-offering first; video removed (`removeTrack`); hold and resume by direction (sendonly, inactive, sendrecv); a re-offer that changes nothing; the browser stopping its video transceiver, and a new video track taking the stopped m-line's place. Each for every pairing of who made the first offer and who makes the re-offer. Payload type numbers in SIPSorcery's descriptions checked against RFC 3264 section 8.3.2 throughout. |
| [GlareTests](GlareTests.cs) | Both sides offering at once, with each as the polite side (W3C "perfect negotiation": the polite side's offer is rolled back by the other's); SIPSorcery rolling back its own offer. |
| [IceTests](IceTests.cs) | Candidates only in the descriptions (no trickle); candidates only trickled, with end-of-candidates; ICE restart from either side; media relayed through SIPSorcery's own TURN server, with the browser, SIPSorcery or both relay-only, the browser over UDP or TCP. |
| [DataChannelReliabilityTests](DataChannelReliabilityTests.cs) | Partially reliable data channels (PR-SCTP, RFC 3758). Channels opened by either side with `maxRetransmits`, `maxPacketLifeTime` or `ordered: false` have the same settings on the other side, and the two agree on Forward-TSN. With `maxRetransmits: 0`, ordered and unordered, each way: the first packet of every tenth message is dropped under SIPSorcery's SCTP ([SctpPacketFilter](Harness/SctpPacketFilter.cs)), the sender gives those messages up and sends a FORWARD TSN, none of them arrives and every other message does, in order on an ordered channel. A message lost on the way stays lost on such a channel (Edge on GitHub's Windows runner once lost a packet of its own): up to three are allowed, as long as SIPSorcery isn't the reason, which the filter can tell. A reliable channel with the same drops gets everything. Chrome and Firefox fill packets, splitting a message across two, so a packet they send can also take the end of the message before; the filter follows fragments by TSN and counts those as dropped too. |
| [LargeTransferTests](LargeTransferTests.cs) | 200 MB sent by SIPSorcery to the browser over a data channel as fast as it goes: every byte arrives, the channel stays open, and every DTLS datagram from the browser decrypts (issue #1391, whose connections failed part way through on datagrams corrupted by two UDP receives sharing a buffer, fixed by #1895). The browser counts what arrives rather than keeping it. `SIPSORCERY_BULK_MB`, `SIPSORCERY_BULK_BUFFERED` (the `bufferedAmount` limit the sender waits under, 4 MB by default, 0 for none) and `SIPSORCERY_BULK_LOSS` (outgoing DATA packets dropped per 1000) turn it into a throughput measurement; the output logs the SCTP sender's windows each second. |
| [TransportWideCCTests](TransportWideCCTests.cs) | Transport-wide congestion control feedback (issue #381). The browser sends video of random pixels, which no encoder can compress, so it sends as much as its bandwidth estimate allows. With the transport-wide sequence number agreed, SIPSorcery's feedback takes the browser's estimate (`availableOutgoingBitrate`) past three times its 300 kbit/s start within seconds: Chrome and Edge reach over 3 Mbit/s in half a second. Without it, the estimate stays where it starts, which shows it's SIPSorcery's feedback that does it. The browser's own feedback on SIPSorcery's video reaches SIPSorcery and is read. Firefox gives no `availableOutgoingBitrate`, so only the feedback is checked against it. A second test sends 1080p of moving tiles from the browser with `x-google-start-bitrate` on SIPSorcery's VP8 format: SIPSorcery's answer carries it, and Chrome and Edge send 1920 wide within 5 s. Without it they start smaller and took 42 s to get there with SIPSorcery's feedback and more than 45 s without, so the feedback alone doesn't fix issue 381's slow ramp. Firefox and Safari don't know the parameter; the test only logs what they send. |
| [Vp8CodecTests](Vp8CodecTests.cs) | Real VP8 between SIPSorcery.VP8 and the browser's own codec, each way at once. The browser decodes every frame SIPSorcery encodes, at a size that isn't whole macroblocks and through a bitrate change and a requested key frame, and shows the colours sent; SIPSorcery decodes the browser's frames to one even colour, as the page draws them. |
| [Av1CodecTests](Av1CodecTests.cs) | The same for SIPSorcery.AV1. Also the browser's video with packets left out before they make frames, which is right again from the key frame asked for; and Chromium's with three temporal layers (L1T3), decoded whole and without the highest. |
| [SdpLabTests](SdpLabTests.cs) | `sipsorcery sdp lab --browser` ([docs](../../docs/sdp-inspector.md)), worked by its buttons, with the inspector page in one tab and the lab's peer page in another in place of `harness.html`. Our offer answered by the browser, its audio and video and their SSRCs shown beside ours; the browser's video set to recvonly from the inspector page and offered by the browser, read from the grid's cells; the peer page loaded again, which starts a new session; and the browser's audio stopped and started again, on the same m-line. The lab's sources and pages are compiled in from the CLI. |

Not covered yet: codecs other than VP8, a remote offer rolled back
(SIPSorcery doesn't support it), real NAT, IPv6, and connections that fail or recover
(consent freshness).

## Known failures

The first runs (Chrome, Edge and Firefox on Windows, December 2026) found five SIPSorcery bugs.
All five are fixed, so no test is skipped. A test that fails on a known SIPSorcery bug is skipped,
with the bug as the reason (`Skip` on its `InlineData` row) and listed here, so that a failure in CI
is something new; the bug's fix takes the `Skip` off.

Answering a browser's re-offer that adds video, with the track added between `setRemoteDescription`
and `createAnswer`, is fixed: the track went on a second stream, so the answer's new m-line was
inactive and echoed the offer's formats, rtx for the RED it dropped among them, which Chrome, Edge and
Safari refuse. It now takes the stream the offer's m-line made, as W3C `addTrack` takes a transceiver
that has no track and has never sent, and the answer sends on it with the offer's formats the track has.

A SIPSorcery peer with only audio couldn't answer a browser's audio and video offer either: the
answer's video m-line, which it has no track for, kept the rtx for the RED it dropped, and Chrome
refused the answer. An rtx whose `apt` isn't on the m-line is now left out (RFC 4588 section 8.1)
(`OfferAnswerTests.AudioVideoOfferToAudioOnlyPeer`).

Two were the direction SIPSorcery's re-offer gave an m-line: a track set inactive with
`SetMediaStreamStatus`, to hold the call (RFC 3264 section 8.4), was offered sendrecv, and is now
offered inactive; after `removeTrack` the m-line was offered inactive, and is now recvonly, as W3C
has it.

`createDataChannel` on a connected call without a data channel, which threw "No SCTP transport is
available", is fixed: the channel waits, connecting, and raises `negotiationneeded`; the next offer
adds the m=application line, and the SCTP association starts over the call's DTLS transport once
the exchange completes, whichever side offers.

The fifth, ICE restarts started by SIPSorcery failing now and then, is fixed (#2023, #2024). Chrome
makes a restart's offerer controlling while SIPSorcery keeps its role, so the two could claim the
same role, and SIPSorcery failed a pair on a 487 instead of switching role (RFC 8445 section
7.2.5.1); it also checked the browser's address from before the restart, which answered 401, and
declared ICE failed without waiting for the browser's end-of-candidates (RFC 8838). SIPSorcery now
settles a role conflict by tiebreaker, leaves the old candidates out of the restart's checks and
waits. Each test's output logs the code of any error the browser answers a check with, and
SIPSorcery's own ICE log shows the conflicts it settles.

## Firefox

A page that isn't capturing gets host candidates from one interface only, the one Firefox's
default route goes out of, which it finds by "connecting" a UDP socket to a public address. On
GitHub's Ubuntu runner that failed ("failed to find default addresses" in its ICE log), so
Firefox gathered no candidates at all. The page therefore holds a fake microphone in Firefox
(`media.navigator.streams.fake`, with `media.navigator.permission.fake` so that it counts as
capturing), which makes Firefox gather on every interface, as it would in a call.

Before that, Firefox 162 on Windows also stopped gathering candidates in a session after a
couple of pages, even between two of its own peer connections, and needed a new browser for
each test. With the microphone held, one browser serves the whole run.

## Safari

Safari runs on GitHub's macOS runner (Safari 27.2 on macOS 26), with no headless mode, and gets
a new browser for each test.

Part way through a run macOS asks whether the runner's agent (shown as "hosted-compute-") may
"find devices on local networks", most likely because of SIPSorcery's mDNS queries for Safari's
`.local` candidates. Nobody answers it on a hosted runner, so those queries time out (ICE still
connects, on peer-reflexive candidates), and the prompt takes the focus from Safari, whose Web
Audio then stays suspended. Each test therefore makes Safari the active app (`open -a Safari`)
before it starts the page's audio, and the job uploads a screenshot of the desktop at the end.

Safari sent no canvas video, its video sender's `media-source` stats counting no frames, until
the canvas was kept in memory (`willReadFrequently`) and asked for each frame it draws
(`requestFrame`). Each test's output gives the frame counts.
