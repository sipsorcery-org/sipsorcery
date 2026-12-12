# Browser interop tests

Tests of SIPSorcery's `RTCPeerConnection` against real browsers: SDP offer/answer,
renegotiation, glare and ICE. Each test runs the same scenario with a SIPSorcery peer
connection on one side and a browser's on the other, usually once with each side making the
offer.

They're not unit or integration tests and don't run with them: they need a browser installed.
CI runs them in [browser-interop.yml](../../.github/workflows/browser-interop.yml), one job per
browser.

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
  but isn't expected to decode them. These tests are about SDP and ICE, not codecs.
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
| [OfferAnswerTests](OfferAnswerTests.cs) | Audio; audio, video and a data channel bundled; a data channel alone; video with no codec in common rejected with port 0. |
| [RenegotiationTests](RenegotiationTests.cs) | Video added to an audio call; a data channel added to an audio call; video removed (`removeTrack`); hold and resume by direction (sendonly, inactive, sendrecv); a re-offer that changes nothing; the browser stopping its video transceiver, and a new video track taking the stopped m-line's place. Each for every pairing of who made the first offer and who makes the re-offer. Payload type numbers in SIPSorcery's descriptions checked against RFC 3264 section 8.3.2 throughout. |
| [GlareTests](GlareTests.cs) | Both sides offering at once, with each as the polite side (W3C "perfect negotiation": the polite side's offer is rolled back by the other's); SIPSorcery rolling back its own offer. |
| [IceTests](IceTests.cs) | Candidates only in the descriptions (no trickle); candidates only trickled, with end-of-candidates; ICE restart from either side; media relayed through SIPSorcery's own TURN server, with the browser, SIPSorcery or both relay-only, the browser over UDP or TCP. |

Not covered yet: codecs (the payloads aren't real media), a remote offer rolled back
(SIPSorcery doesn't support it), real NAT, IPv6, and connections that fail or recover
(consent freshness).

## Known failures

The first runs (Chrome, Edge and Firefox on Windows, December 2026) found five SIPSorcery bugs,
still open, so these tests fail. The CI jobs fail the same ones on all four browsers:

| Tests | Bug |
|---|---|
| `AddVideo`, browser re-offering | Answering a re-offer that adds a stream ignores the track the application adds between `setRemoteDescription` and `createAnswer`, which goes on a second stream: the answer's m-line is inactive, with every format of the offer echoed back (Chrome and Edge refuse it; Firefox takes it and no video flows). |
| `AddDataChannel`, SIPSorcery re-offering | `createDataChannel` on a connected call without a data channel throws "No SCTP transport is available" instead of adding one in the next offer. |
| `HoldAndResume`, SIPSorcery re-offering | A track set inactive with `SetMediaStreamStatus` is offered as sendrecv. |
| `RemoveVideo`, SIPSorcery re-offering | After `removeTrack` the m-line is offered inactive; W3C makes it recvonly. |
| `IceRestart`, SIPSorcery restarting, now and then | Each test's log shows the browser answering SIPSorcery's checks with errors after a restart, for two reasons. Chrome makes a restart's offerer controlling while SIPSorcery keeps its role, so both sides can hold the same role, and Chrome answers with 487 Role Conflict; SIPSorcery takes that as a failed pair instead of switching role and checking again (RFC 8445 section 7.2.5.1), and never looks for a conflict in the checks it receives (section 7.3.1.1). And SIPSorcery checks the browser's address from before the restart (peer reflexive, kept so that media from it is still let in) with the new credentials, which the browser's old port answers with 401; a restart's checklist should hold only the new candidates (section 9). SIPSorcery declares ICE failed as soon as every pair has failed, without waiting for the browser's end-of-candidates (trickle ICE, RFC 8838), so with few pairs one round of errors ends it while the browser stays connected. About one run in eight locally (Chrome, 487); on CI, Chrome and Safari (a 401 on Safari). When the browser restarts it gets 487s too, but SIPSorcery takes the browser's nominations whatever its role, so those tests pass. |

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
