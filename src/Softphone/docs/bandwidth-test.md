# A test call: what the path between two softphones can carry

Ideas and a recommended design, written on 13 December 2026 from the desktop's
[DESIGN.md](../desktop/DESIGN.md), the iPhone's [PLAN.md](../ios/PLAN.md) and
[README.md](../ios/README.md), the shared host (`shared/Phone.cs`, `shared/VideoRate.cs`,
`shared/MediaRelay.cs`), the iPhone's media (`ios/NativeMedia.cs`, `NativeSend.cs`,
`NativeReceive.cs`, `JitterBuffer.cs`, `RtpStats.cs`), the Connection tab
(`desktop/wwwroot/connection.js`), and the library's RTP and RTCP code. Steps 1 and 2 are built
(see [What's built](#whats-built)). One small spike was run to settle whether the library can carry a probe stream today
([The spike](#the-spike)): it can.

## Why

On 13 December 2026 calls from the desktop on Wi-Fi to the iPhone on 5G stalled and dropped. The
phone's round trip swung from a few hundred milliseconds to over 10 s, Cloudflare's speed test
sometimes gave an upload of about 48 kbit/s, video stalled within seconds and audio only just held.
Each fix since (a bounded TURN-over-TCP queue, gathering from every server, video rate control,
Opus on the phone) was a guess from speed tests to a third-party server and from what the calls'
logs showed afterwards.

A speed test measures something else:

- **It's the wrong path.** It measures you to the test's server, not the path a call takes: direct
  between the two ends, through a TURN relay over UDP, or through one over TCP, with the other
  person's link at the far end.
- **It's the wrong traffic.** Its upload is TCP over HTTP, which fills whatever buffer there is
  until it loses a packet and backs off. A call is a steady UDP stream that wants low delay. A
  link can pass a speed test and still queue a call's packets for seconds.
- **It's one way at a time and one end at a time.** A call needs both ends' uplinks, and both
  directions at once.

So the idea: one person calls another (desktop to iPhone, say) with a **test call**. For 15 to 25
seconds the two softphones send each other measured traffic over the path the call took, then
both show what that path can carry right now, each way.

## What to measure, each way

| Measure | What it means | How |
|---|---|---|
| **Path** | Direct (host, server reflexive or peer reflexive), relay over UDP, relay over TCP or TLS; IPv4 or IPv6; which end relays | ICE's nominated pair at each end (`RtpIceChannel.NominatedEntry`, and `Phone.cs`'s `Via()` already says *TURN over TCP*), exchanged so each end knows the other's half. Plain RTP calls: *direct, no ICE*. |
| **Usable rate** | The most that can be sent steadily without loss, or the delay building | A ramp up to where delay or loss starts, then a hold just below it to confirm (see [The ramp](#the-ramp-and-when-to-stop)) |
| **Peak delivered** | What the bottleneck passed when pushed: its capacity, as near as can be told | The highest receive rate over any 500 ms during the ramp. Once a queue has built, the receive rate *is* the bottleneck's rate. |
| **Round trip** | At rest and under load, and how it swings | An echo in every feedback packet, 20 a second: the minimum, the median, the 95th percentile and the worst, at rest and at each step |
| **Queueing** | Whether delay grows with the rate (a deep buffer: typical of cellular) and how deep it gets | One-way delay relative to its minimum, per 100 ms. Its depth at the peak, and how long it takes to drain after the ramp stops. |
| **Loss** | At rest and at the usable rate; random or in bursts | Gaps in the probe's own sequence numbers, after a 50 ms allowance for reordering |
| **Jitter** | How irregularly small, evenly spaced packets arrive (what audio sees) | RFC 3550 interarrival jitter on the heartbeat packets (every 50 ms), and on the call's own audio |
| **Audio's added delay** | How much later the sound arrives while the ramp loads the path | The call's audio packets' transit time (arrival less RTP timestamp) against its minimum: no clock sync needed |
| **Reordering** | How many arrive out of order, and how far | Probe sequence numbers |

**Over TCP, loss shows up as delay.** A relay reached over TCP never loses a packet on the wire:
TCP retransmits, and everything behind the lost segment waits (head-of-line blocking). So over TCP
the delay rules do all the work, and the loss the call would have had shows up as the sender's own
drops: since PR 2025 (merged 13 December) the library drops RTP that has waited over 100 ms in
the TURN TCP send queue, and counts it (`RtpIceChannel.TurnTcpMediaPacketsDropped` and
`…BytesDropped`). The test reads those counters at the sending end and counts the drops as loss.

On Windows, PR 2025 bounds the TURN TCP socket's send buffer to 8 KB (Windows has no
`TCP_NOTSENT_LOWAT`), which caps what the desktop can send through a TCP relay at about 8 KB a
round trip: 650 kbit/s at 100 ms, 220 kbit/s at 300 ms. The test will find that ceiling, and should
say where it comes from when the path is TURN over TCP from the desktop.

## What there is to build on

- **C# owns the SIP leg on both apps.** On the desktop `MediaRelay` passes RTP between the call's
  `RTPSession` and the page; on the iPhone `NativeCallMedia` is the media. Either way the session on
  the SIP side is a C# object in `shared/`'s reach. So a probe that runs on that session is one piece
  of shared code for both apps, and the page's WebRTC (with its own bandwidth estimation, which only
  sees the loopback link to the host) never comes into it.
- **RTCP receiver reports, every 5 s or so.** Each gives the fraction lost, jitter, the highest
  sequence number, and the round trip from LSR/DLSR. `VideoRate` already runs on them, and Call
  quality draws them. They work with any phone, but a 20 s test gets three or four of them: too few
  to steer a ramp. They're the cross-check.
- **TWCC is half there.** The library stamps a transport-wide sequence number on video it sends when
  the header extension is negotiated, parses TWCC feedback, and has a `TWCCBitrateController`, but
  nothing in it builds TWCC feedback from what arrives. Between two SIPSorcery ends there is none.
  REMB is the same: parsed, never sent by the library itself. The desktop page's libwebrtc sends
  TWCC feedback, but only on its loopback link to the host.
- **A data channel exists on WebRTC calls in both apps,** not only the desktop: the SIP leg of a
  WebRTC call is a C# `RTCPeerConnection` (`TextPeerConnection`) on the desktop and the iPhone, with
  SCTP for real-time text. Plain RTP calls have none.
- **The library can send RTP with any payload type** on a stream (`RTPSession.SendRtpRaw`), always
  with that stream's own SSRC and the next sequence number. It drops (with a warning per packet)
  RTP whose payload type isn't one of the stream's formats. And a second SSRC on the same m-line
  confuses it: `MediaStream` keeps one `LastRemoteSeqNum` for the stream, whichever SSRC a packet
  has. So a probe needs a payload type of its own, negotiated, on an m-line it has to itself.

## Ways to drive it

| | Works with | Measures | Cost to build | Verdict |
|---|---|---|---|---|
| **A synthetic probe stream on a payload type of its own,** ramped up and down, with fast feedback from the far end | Two SIPSorcery softphones (both must have the feature) | Everything in the table above, at 100 ms resolution, each way | Shared C#, one small library fix | **Recommended** |
| **Packet trains or pairs:** back-to-back packets, capacity from how far apart they arrive | The same | A capacity hint | Small | Only as a by-product of the ramp's own bursts (below). A separate train sized for a fast link floods a slow one: 20 KB takes over 3 s through 48 kbit/s, and everything after it waits. Wi-Fi aggregation, cellular scheduling and token-bucket shapers also make dispersion read high. |
| **The real codecs at stepped bitrates:** the camera (or a test picture) through the encoder at 300, 600, 1,200 kbit/s | Any phone that takes our video and sends RTCP | Loss and RTT per step, from RTCP every 5 s | The iPhone's encoder already steps (`VideoRate`); the desktop's page encoder is capped at 1.5 Mbit/s and hears nothing of the far end | Later, as a check against phones that aren't ours. Slow (a step needs two or three reports, 10 to 15 s), the encoder overshoots and undershoots, a still picture doesn't fill the rate, and it needs a camera. |
| **The WebRTC data channel** | WebRTC calls between SIPSorcery ends | What a reliable SCTP flow gets | Small to send; nothing to analyse it with | No. SCTP has its own loss-based congestion control, which fills the queue until something drops, so it measures what TCP would get, not what RTP sees. The library's SCTP throughput is unmeasured, and plain RTP calls have no channel. |
| **The RTCP the calls already exchange** | Every phone | Loss, jitter, RTT every 5 s | None: it's there | Yes, but passively: a path summary on *every* call (step 0 below), and the cross-check during a test. Too coarse to steer a ramp. |
| **TWCC or RFC 8888 feedback** (per-packet arrival times) | Browsers and libwebrtc; two SIPSorcery ends once the library generates it | Per-packet delay and loss on real media | A feedback generator in the library and the header extension on every stream | Not for the test: its own feedback is simpler and fully ours. Worth doing later so real calls can run delay-based rate control (GCC) instead of `VideoRate`'s 5 s reports. |
| **Padding-only RTP** on the call's video SSRC (as libwebrtc probes) | In theory any RFC 3550 receiver: the RR counts the packets | Loss and RTT, every 5 s | Small | No: padding-only packets reach other phones' depacketisers and jitter buffers, and nobody has tested what a desk phone does with them. |

## How a test is started and agreed

| Option | For | Against |
|---|---|---|
| **A menu item that places a test call** to a contact | It's a call: it takes the same account, server, ICE settings, relay and media profile as a real call to them, so it tests the path a real call would take. On the iPhone a call is what keeps the app running when locked or in the background (CallKit's audio session), and what a push can wake it for. | The other person's phone rings. That's right (it costs their data and battery, so they should agree), but it means arranging it with them. |
| **A special call target** (`pathtest@sipsorcery.com`) | Tests your own link with no second person | Needs a reflector on sipsorcery.com running the same probe code; tests you to the server, not to anyone. Good as a later addition (below). |
| **An SDP offer that marks the test** (the probe's own payload type on the video m-line) | Standard offer/answer: a phone that doesn't know the format turns the m-line down (`m=video 0`), as the spike showed, and the call is an ordinary audio call. Nothing new for proxies. | On its own it doesn't stop another phone ringing. |
| **`Require: sipsorcery-pathtest`** (RFC 3261 §8.2.2.3: a UAS that doesn't know the option tag must answer 420 without ringing) | Other phones wouldn't ring at all | A B2BUA in the middle (Asterisk, FreeSWITCH, perhaps sipsorcery.com's application server) is the UAS for our INVITE and would answer 420 itself, so two softphones registered to a PBX could never test. Older SIPSorcery softphones ignore it anyway. Not by default. |
| **OPTIONS first**, to see whether the contact supports it | No ring if they don't | An iPhone that's been suspended isn't registered over a live connection, and the server pushes only for INVITE. Forked to several devices, the answers don't say which will answer. |
| **In-dialog INFO** (RFC 6086 Info Package `sipsorcery-pathtest`) | Reliable, goes through any proxy, shows on the SIP ladder, gets through when the media path has collapsed | Too slow and too heavy for feedback during the ramp. Right for the results and for an abort. |
| **In-dialog MESSAGE** | | MESSAGE is meant for instant messages; RFC 6086's INFO is the method for application data in a dialog. |
| **A test on a call that's already up** | No extra ring | The probe needs an m-line of its own, so a re-INVITE adds one (a second video line on a video call), and the real media competes with the measurement. Later. |

**Recommended:** a **Test the connection** item for a contact (People's details, Recent's row
menus) that places a test call. Its INVITE is an ordinary call's offer (audio as usual, the
contact's Media setting deciding plain RTP, SRTP or WebRTC) with one more m-line, video, offering
only the probe format. The other softphone rings it as *Connection test from Alice*, with Accept
and Decline. Once it's answered and the media is up, the test runs by itself; the two people can talk
meanwhile, as on any call. The results are exchanged in an INFO each way, shown at both ends, and
the call stays up until someone ends it (with **Test again** and **Test through the relay**, which
places the next test with Always relay on for that call alone).

**When the far end isn't a SIPSorcery softphone with the feature,** its answer turns the video line
down. The caller's app then says *Bob's phone can't do connection tests: this is an ordinary call
now*, and the call goes on as audio. To make that rare:

- The softphones say who they are. Both send the library's default User-Agent today
  (`sipsorcery_v` and the library's version), as does every other SIPSorcery app. They should send
  their own (`SIPSorcery-Softphone/0.0.1 (iOS)`), which `Phone.cs` already records for each call as
  `TheirPhone`.
- The menu item is offered plainly for contacts last seen on a softphone that does tests, and with a
  note for the rest: *Bob's phone may not do connection tests; if not, this rings as an ordinary
  call.*

An older SIPSorcery softphone without the feature turns the line down the same way: the library
can't take a format it doesn't know.

## Recommended design

### The test call's SDP

```
m=audio 50398 RTP/SAVP 9 0 8 101            (as any call: the contact's Media setting)
...
m=video 50400 RTP/SAVP 125
a=rtpmap:125 x-sipsorcery-probe/90000
a=fmtp:125 v=1
a=sendrecv
```

- The probe is a video format of its own, `x-sipsorcery-probe/90000`, at a dynamic payload type.
  The `fmtp` carries the protocol version, so a later version can be offered alongside.
- It goes on the video m-line because RTP media lines get ICE, bundling, SRTP (SDES or DTLS) and
  RTCP from the library for nothing. A test call carries no camera, so the line is free.
- Its packets use the video stream's own SSRC and sequence numbers (`SendRtpRaw(video, …, 125)`),
  so the far end's ordinary RTCP receiver reports cover the probe too: loss, jitter (the RTP
  timestamp is the send time at 90 kHz) and the round trip. The spike saw them.
- The library adds `a=rtcp-fb` lines (nack, pli, fir, transport-cc) to every video format,
  this one included. They do no harm and can stay.
- **Not a video call.** `MediaRelay.HasNegotiatedVideo` and `NativeCallMedia`'s `Video` would see
  this as video today (`GetSendingFormat` finds the probe format). Both must leave a video line out
  whose only format is the probe, so the desktop doesn't offer the page a video track and the iPhone
  doesn't start the camera.

### Roles and phases

Both ends run the same code. The caller leads the schedule; each end sends its own load and runs
its own ramp from the other's feedback; each end analyses what it receives.

| # | Phase | Who sends | What | Ends when | Typical | Worst |
|---|---|---|---|---|---|---|
| 0 | **Hello** | Both | Heartbeats, 20 a second, about 200 bytes, each carrying its feedback; the caps each end allows (its ceiling and byte budget) | Each end has 2 s of the other's heartbeats and 10 round trips; or 5 s with none: *nothing arrives from Bob* | 2 s | 5 s |
| 1 | **You → them** | The caller's load; the callee's feedback | The ramp, a drain, a hold | A stop rule, the ceiling or the budget | 5–8 s | 10 s |
| 2 | **Them → you** | The callee's load; the caller's feedback | The same | The same | 5–8 s | 10 s |
| 3 | **Both ways** | Both | Each direction's load at 70% of its usable rate | 2 s | 2 s | 2 s |
| 4 | **Results** | Both | An INFO each way with that end's analysis of what it received, and its half of the path | Both answered 200 | < 1 s | 5 s |

Phase 3 checks what a video call does: two streams at once. Wi-Fi shares its airtime between the
two directions, and a cellular uplink can suffer from a busy downlink, so each way alone passing
isn't proof that both pass together. It's skipped when either direction's usable rate is under
200 kbit/s.

Heartbeats run in both directions throughout, so there's always feedback, a round trip and an
audio-shaped stream to measure jitter on. They're small (about 40 kbit/s with SRTP, UDP and IP).

Either end can stop the test early (its user, or a rule) with an abort packet and an INFO giving the
reason. A change of the ICE pair mid-test (a restart, a Wi-Fi to cellular move) ends it with *the
path changed*.

### The packets

Every probe packet is an RTP packet on the video stream, payload type 125. The RTP header's
timestamp is the send time in 90 kHz units and its marker bit ends a burst. The payload:

```
 0                   1                   2                   3
 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| version=1     | type          | phase         | step          |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| test id                                                       |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| probe sequence number (one counter per type)                  |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| send time, µs since the sender's test start                   |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| burst number                  | index in burst| burst length  |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| step's target rate, kbit/s                                    |
+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
| the type's body                                               |
| fill to the packet's size                                     |
```

The test id is 32 random bits, picked by the end that starts the test; the other end takes it from
that end's hello. A call's first test both ends start as it connects, so the callee takes the
caller's from its first hello. Not from the Call-ID: a B2BUA (sipsorcery.com is one) gives each leg
its own. Each end keeps the ids its call's tests have had, so a stray packet from an earlier test
(*Test again*) never starts or joins another. Types:

- **Hello** (phase 0): the sender's caps (ceiling in kbit/s, budget in KB), whether it's on a metered
  network, and its half of the path (candidate type, protocol, relay protocol, IP version).
  Repeated until the other end's feedback acknowledges it.
- **Heartbeat**: carries **feedback** (below), sent every 50 ms in both directions.
- **Load**: the ramp's packets. Fill only. Random fill, not zeros, for plain RTP over a link that
  compresses (SRTP is incompressible anyway).
- **Abort**: a reason code, repeated three times. The INFO says it again, reliably.

**Feedback** (in each heartbeat) has running totals since the test began: load and heartbeat
packets and bytes received, the audio stream's bytes, the highest probe sequence, and packets lost,
reordered and duplicated. Totals, not counts per window, so a lost or late feedback packet loses
nothing: the next one has it all. Then the last three 100 ms windows' figures: each window's number
(by the sender's send times, so a window means the same at both ends), the minimum, median and
maximum one-way delay (relative to the receiver's running minimum, in 0.1 ms), and the burst
capacity sample (below). Then the echo: the send time of the newest packet received and how long it
was held before this feedback went, from which the sender works out the round trip (as RTCP's LSR
and DLSR do). About 150 bytes.

### Sending: bursts like video frames

The load goes out in bursts, 30 a second, each burst the step's rate divided by 30, in packets of
1,200 bytes of RTP payload (the library's own video packet size, `RTP_MAX_PAYLOAD`, which keeps
under the MTU with SRTP, TURN's ChannelData or Send indications, IPv6 and a VPN): at 150 kbit/s one
packet every other burst, at 1.2 Mbit/s four or five, at 4 Mbit/s fourteen.

That's how the iPhone's video goes out (VideoToolbox's frames, packetised and sent back to back:
the library has no pacer), so the test meets the path as video does. And each burst is a free packet
train: once a step's bursts have three or more packets, the receiver works out each burst's bytes
after the first over the spread of their arrivals, and reports the median as a capacity sample. It's
only a hint, for the reasons in the options table; the ramp decides.

A burst is a group, as libwebrtc's GCC groups packets sent within 5 ms: the delay trend uses each
burst's first packet, and the spread within the burst is the capacity sample.

Timing: a dedicated sending thread on each end (on the iPhone at user-interactive quality of
service), keeping its own clock (a `Stopwatch`) and sending whatever bursts are due each time it
wakes, as the library's `AudioFramePacer` does for audio. Windows' default timer wakes about every
15.6 ms, so on the desktop the rate stays right but the spacing is uneven (sometimes two bursts
together). It doesn't matter much: every packet carries its actual send time, and nothing in the
analysis assumes the nominal spacing.

### The ramp, and when to stop

Each direction's sender steps through these rates (kbit/s), 400 ms each (twelve bursts), up to the
lower of the two ends' ceilings:

```
150  200  250  330  430  560  720  940  1200  1600  2000  2700  3500  4000
```

About 30% a step: the knee is found to within a step, and the peak delivered and the hold refine it.
The rates are the load alone; the call's audio is on top, and is counted in what arrives.

**The feedback clocks the ramp.** A step only goes up once feedback covering at least half of the
step before has come back, clean. The feedback comes back over the other direction, and that may be
the weak one (on 13 December, the phone's uplink, which the call's audio alone could fill). When it's
slow, the ramp waits rather than climbing blind past the point where it should have stopped. The
result then says the feedback came back late, which is itself a finding about the other direction.
A direction whose heartbeats queue in the hello phase drops them to 5 a second, to leave its link to
the audio and the feedback.

The receiver keeps the minimum one-way delay it has seen (`t_received − t_sent`, with the two
clocks' offset in it; only differences matter) and works out the queue as each packet's delay less
that minimum. A window's **standing queue** is the smallest queue of its packets: jitter only adds
to delay, so the least-delayed packet shows what's queued for everyone.

The sender, from the feedback, stops the ramp at the first of:

1. **Delay building:** the standing queue above *T* for three windows running, where *T* is the
   larger of 25 ms and the hello phase's 95th percentile queue (a jittery link gets more room); or
   above 150 ms in any one window (a deep buffer, or TCP's head-of-line blocking).
2. **Loss:** more than 2% of the step's packets lost (and twice the hello phase's rate), or more
   than 5% in any one window. TURN TCP drops at our end count as lost.
3. **No feedback** for 1 s or four base round trips, whichever is longer: stop sending load at
   once, since the path may be flooded or gone (late feedback only holds the ramp; none at all stops
   it). Nothing for 5 s ends that direction with *nothing came back*.
4. **The ceiling or the budget:** the agreed ceiling, or the byte budget (either end's, whichever is
   smaller), even mid-step.

Then:

- **Drain:** heartbeats only, until the standing queue is back under *T* (at most 3 s). How long
  that takes, times the peak delivered, is the queue's depth in bytes; the standing queue at the
  stop is its depth in milliseconds.
- **Hold:** 1.5 s at the lower of the last clean step and 90% of the peak delivered. It passes if the
  standing queue stays under *T* and loss under 1%. If not, 1.5 s at three quarters of that, once.
- **If even the first step (150 kbit/s) overloaded the path,** the hold is skipped: the peak
  delivered during that step is the answer (*less than 150 kbit/s: about 120 got through*), and the
  drain shows how deep the queue is.
- **If the hello phase already shows the queue growing** (the heartbeats and the audio alone are too
  much), that direction skips its ramp altogether and says how much got through. The 13 December
  uplink would have ended there, within a few seconds: G.722 audio alone is about 85 kbit/s with
  its RTP, SRTP, UDP and IP headers, more than a 48 kbit/s uplink carries, which may be why the
  audio only just held.

What a direction's result is:

- **Carries**: the rate of the hold that passed (load plus audio), or *less than* the lower hold's
  rate if neither passed.
- **Peak delivered**: the highest receive rate over 500 ms.
- **Queue**: none (stopped on loss, or reached the ceiling), or *builds above X kbit/s, to Y ms deep*.
- **Round trip**: at rest (minimum, median, 95%, worst), during the hold, and at the peak.
- **Loss**, **jitter**, **reordering**: at rest and during the hold.
- **Audio's added delay** during the hold and at the peak: the call's own audio, arriving later
  while the load runs.

### The round trip

Every feedback echoes a send time and a hold time, so the sender gets a round trip 20 times a
second: at rest in the hello phase, and loaded during its ramp (the queue in its own direction, plus
whatever the heartbeats meet coming back). The RTCP receiver reports' round trip, every 5 s, is the
cross-check, and also what's left when the probe's feedback stops. Apple's *responsiveness* (round
trips per minute under load, from `networkQuality`) is the same idea and could be shown that way.

### Showing it

**During the test**, on the stage where a call's video would be: *Testing the connection to Bob*,
the phases as steps (*Getting ready · You → Bob · Bob → you · Both ways · Done*), and a chart per
direction, live: what was sent and what arrived (the rate, as bars), and the standing queue (a line),
against time. Both ends see the same, each from its own side. The call's controls stay as they are
(Mute, End).

**At the end**, a summary card with the two directions as columns, as Call quality's ↑ Sent and ↓
Received are, so there's no *you* and *them* to work out:

```
Connection to Bob · 13 Dec 2026 14:05 · 24 s
Path: relay, Cloudflare, your end over TCP · Bob direct, on mobile data (5G), IPv4

                     ↑ You → Bob          ↓ Bob → you
Carries              1.2 Mbit/s           90 kbit/s
Peak delivered       1.6 Mbit/s           110 kbit/s
Queue                builds above 1.6     builds above 110 kbit/s, to 2.3 s
Round trip           85 ms at rest (95%: 140) · 160 ms loaded · 2.4 s at Bob's peak
Lost                 0.1%                 4%, in bursts
Jitter               6 ms                 38 ms
Good for             HD video (720p)      audio only

Video both ways: no. You can send Bob video at up to 1.2 Mbit/s; Bob's side carries his voice,
and queues seconds before it drops.
```

*Good for* uses the steps `VideoRate` already has, counting the rate beyond the audio: HD from 900
kbit/s (720×1280 at 30 fps), video from 300 (360×640 at 30), small video from 100 (down to 180×320 at
15 fps, `VideoRate`'s floor), audio only below that, and *not even audio* when the heartbeats and
the audio alone queue, or audio's added delay passes 400 ms.

**Kept with the call.** A test call is a call: it goes in Recent and the history (marked as a test),
and its record goes with the saved diagnostics as any call's does (`snapshots.js`, `diag-save`,
`CallHistory.SaveDiagnostics`), with the test's windows and every probe packet's send and arrival
times (a few thousand for a test: well under 1 MB of JSON), so a test can be looked at again or sent
with a bug report. The Connection tab gets a *Connection test* section for a test call, live or
saved: the charts and the numbers. People's details show the last test with that contact: *2 h ago · ↑ 1.2
Mbit/s ↓ 90 kbit/s · relay (TCP)*.

**Shared.** *Copy summary* puts the card's text on the clipboard; on the iPhone, the share sheet.
The log (both apps) gets one line per step and the result, as `native video:` lines do now, so a
shared iPhone log has it too.

### Feeding the next call

A test is a snapshot: a mobile link's capacity changes by the second. So a result sets where the
next call starts, never what it's held to.

- **Video's starting rate.** `VideoRate.StartKbps` is a fixed 300 kbit/s, which on a good path takes
  20 s of +25% steps to reach 1.5 Mbit/s, and on a bad one is already too much. With a fresh result
  for this contact (below), it starts at 80% of what the test found for video in that direction
  (*carries* less the audio), between 100 and 1,500, and for its first minute goes no higher than
  1.25 times the peak delivered. After that it's as now.
- **Video off from the start** when the direction carries less than `VideoRate`'s floor (100
  kbit/s) beyond the audio: the call starts with video paused (as `VideoRate` pauses it now) and
  says why: *Bob's connection can't carry your video right now*, with *Try video*.
- **The audio codec**, once Opus is on both apps: on a path under about 100 kbit/s, or through a TCP
  relay that queues, offer Opus first at 24 kbit/s with 40 ms packets (fewer packets, less overhead
  per byte, fewer TCP segments), rather than G.722.
- **The desktop's page** caps its camera at 1.5 Mbit/s because it hears nothing of the far end
  (DESIGN.md, *Things learned*). Until it does, a fresh result can set its video sender's
  `maxBitrate` instead.
- **What *fresh* means:** the same contact, the same network at our end (Wi-Fi or mobile data, and
  the public address STUN gives) and at theirs (from their hello), within 15 minutes on mobile data
  or 2 hours otherwise. Kept in `pathtests-<profile>.json` beside the history. Not the Wi-Fi network's
  name: on the iPhone that needs the location permission and an entitlement.
- **Over time,** the saved results show whether `VideoRate`'s thresholds (10% loss, a queue of 150 ms
  or half the best round trip) suit the networks the apps actually meet.

### What it costs

The worst case is a path that takes the whole ramp each way:

| | Each way | Both ways |
|---|---|---|
| Hello and heartbeats, the whole test | 40 kbit/s × 25 s ≈ 125 KB | 250 KB |
| The ramp to 4 Mbit/s | ≈ 930 KB | 1.9 MB |
| The hold, 1.5 s at 3.4 Mbit/s | ≈ 640 KB | 1.3 MB |
| Both ways, 2 s at 70% | ≈ 700 KB | 1.4 MB |
| The call's audio (G.722, with its headers) | 85 kbit/s × 25 s ≈ 265 KB | 530 KB |
| **Each end's data used (sent and received)** | | **about 5 MB, in about 25 s** |

That's the most. The cost follows what the path can carry: a direction through a slow link stops at
its first step, or skips its ramp. The 13 December phone's uplink would have ended its direction
within a few KB; the other direction, into the phone over 5G's usually much faster downlink, could
still have ramped, and that's most of what the phone would have used.

- **The ceiling** defaults to 4 Mbit/s, about two and a half times the most a call sends (video at
  `VideoRate.MaxKbps`, 1.5 Mbit/s, plus audio). A link that carries 4 Mbit/s carries any call these
  apps make, so pushing further tells us nothing we'd use, and costs data. It isn't a capacity test.
- **Light mode,** for a metered network: a ceiling of 1.6 Mbit/s (still enough to show HD video
  fits), a 1 s hold and no both-ways phase: about 1.5 MB each end at most. The iPhone knows a metered
  network from `NWPathMonitor` (`isExpensive`: mobile data or a hotspot); with Low Data Mode on
  (`isConstrained`) it asks before testing. Windows says whether a connection is metered
  (`NetworkInformation.GetInternetConnectionProfile().GetConnectionCost()`). Either end being metered
  makes the test light: each end's hello says so, and the smaller caps win.
- **The budget** is a hard stop in bytes, per direction, checked as each burst goes; the whole test
  stops at 40 s whatever happens.
- **The relay:** through Cloudflare's TURN, the test's traffic counts against the TURN key's account
  as any call's does. A few MB a test.

### On each app

**Both: shared C#.** The probe runs on the call's `RTPSession` on the SIP side, in `shared/`: it sends
with `SendRtpRaw` on the video stream and reads `OnRtpPacketReceived` for the video stream (the probe)
and the audio stream (its bytes and transit times). It needs nothing from the page or from native
media.

**What the listener hears** is the other half of audio's story: how the receiving end's jitter
buffer copes while the load runs. Each app has its own, and adds its figures for the test's phases
to the result: on the iPhone, `JitterBuffer`'s counters (`LatePackets`, `Underruns`,
`ConcealedSamples`, `TargetMs`), read at each phase's start and end; on the desktop, the page's
WebRTC stats for the received audio (`concealedSamples`, `jitterBufferDelay`), which Call quality
already reads. Audio is relayed packet by packet with its timing kept, so they're the SIP leg's.

**The desktop.** `MediaRelay` relays the call's audio to the page as usual and leaves the probe's video
line alone. The page draws the test card and the charts from messages the host sends (`pathtest` with
each window as it comes, then the result), as it draws Call quality. The sending thread is the host's.

**The iPhone.**

- **A test call is a CallKit call,** placed and answered like any other (`CallCenter`,
  `CallKitProvider`). That's what lets it carry on with the phone locked or the app in the
  background: idle in the background, the app is suspended within seconds. An incoming test call to
  a suspended app comes by VoIP push like any call and must be reported to CallKit; once its INVITE
  arrives, the call's name is updated to *Alice · connection test* (`CXCallUpdate`).
- **No camera, no encoder:** nothing of VideoToolbox, and nothing of the repo's managed OpenH264
  port, which must never ship. The probe is synthetic.
- **CPU.** A UDP send costs the phone about 0.4 ms of kernel time at the low clock it runs 20 ms
  bursts at (PLAN.md, *CPU and battery*). At the top of the ramp, 4 Mbit/s is about 420 packets a
  second: up to 17% of a core for a few seconds, less in practice since bursts that long run at a
  higher clock. Receiving, SRTP decryption is BouncyCastle's table-based AES on ARM: 500 KB a second to
  decrypt at 4 Mbit/s. Both want measuring with the app's own readings (`ThreadCpu`, `Steps` with a
  *probe* step); if they're heavy, the phone's ceiling can be lower than the desktop's.
- `NativeCallMedia` leaves the probe's video line alone: no `NativeVideo`, so no `NativeSend`
  (camera, encoder, `VideoRate`) and no `NativeReceive` (decoder, display layer), and no camera
  prompt. `NativeSend`'s `VideoRate` is where the results go on the next real call.

**The library.**

- **A fix, as its own PR:** `VideoStream` tries to depacketise every packet of a format it has no
  depacketiser for, and warns each time (*Video depacketisation logic for codec x-sipsorcery-probe has
  not been implemented*): 2,000 warnings for 2,000 probe packets in the spike. The softphone's
  `LibraryLog` passes on one every 10 s, but formats and rate-limits each (a regular expression per
  line) on the receive thread. It should hand such packets straight to `OnRtpPacketReceived`, as
  `AudioStream` does.
- Nothing else for the test. The TURN TCP drop counters are public since PR 2025.
- Later, for real calls: generate TWCC (or RFC 8888) feedback, so `VideoRate` can become delay-based.

### Where the code goes

- `shared/PathTest.cs`: the protocol (the packets, hello, feedback, abort), the sender's ramp and
  stop rules, the receiver's windows, and the result. Its clock is the caller's, as `VideoRate`'s is,
  so its rules can be tried with simulated ones.
- `shared/PathTestRunner.cs` (or inside `Phone`): one test on one call's `RTPSession`: the sending
  thread, the receive handlers, the TURN TCP counters, the INFO.
- `Phone.cs`: placing a test call (`dial {…, test: true}`) with the probe's m-line; ringing an
  incoming one as a test; Accept; the Info Package (`Recv-Info: sipsorcery-pathtest` on the INVITE
  and 200, `Info-Package: sipsorcery-pathtest` on the INFO, RFC 6086); its own User-Agent; the
  history entry's kind; `pathtests-<profile>.json`.
- `MediaRelay.HasNegotiatedVideo`, `NativeCallMedia`: a probe-only video line isn't video.
- The page: the menu items, the test card and charts, the summary, the Connection tab's section,
  People's last test, Settings (*Accept tests from contacts*, light mode).
- iOS: CallKit naming for test calls; `NWPathMonitor` for metered and Low Data Mode; the sending
  thread's quality of service.
- Tests: the rules against simulated links with a known answer (a rate limit, a queue depth, random
  and burst loss, a TCP-like stall), as `VideoRate` was tried against a simulated 300 kbit/s uplink
  with a 5 s queue; and two `RTPSession`s on loopback, as the spike.

A **simulated link** in diagnostics mode would let the test be checked against a known answer in the
apps themselves: the Network tab's loss sliders, joined by a rate and a queue depth for what we send
on the SIP leg.

### Steps

0. **A path summary on every call, from what's already there.** Each call's saved diagnostics and
   Call details get the path (the ICE pair, the relay and its protocol), the round trip's minimum,
   median, 95th percentile and worst from RTCP, and the loss. No new traffic, works with any phone,
   and shows how much the round trip swings on a real call. Small.
1. **The library fix** (non-codec formats skip depacketising), and `PathTest` with its rules,
   tested against simulated links.
2. **Desktop to desktop:** the test call, the probe, the results in the log and the summary card.
   Then through Cloudflare (Always relay), over UDP and over TCP.
3. **The iPhone:** CallKit, push, metered networks, its CPU; desktop to iPhone on Wi-Fi, then on 5G.
4. **Feeding the next call:** `VideoRate`'s start and early ceiling, video off from the start, the
   page's `maxBitrate`.
5. **Later:** a reflector on sipsorcery.com (`pathtest@sipsorcery.com`, the same code in
   sipsorcery-servers2) to test your own link with no second person; a test on a call that's already
   up; a video check with the real encoder against phones that aren't ours.

### What's built

Steps 1 and 2, desktop to desktop (13 December 2026):

- **The library fix:** `VideoStream` says once per format, not per packet, that it has no
  depacketiser for it; the packets still reach `OnRtpPacketReceived`
  (`test/unit/net/RTP/VideoStreamNoDepacketiserUnitTest.cs`).
- **`shared/PathProbe.cs`** (the format, the header, the m-line), **`PathTest.cs`** (the phases, the
  ramp and its stop rules, the receiver's windows, the report), **`PathTestReport.cs`** (the reports
  and the summary card's words), **`PathTestRunner.cs`** (one test on a call's `RTPSession`: its
  thread and clock, ICE's pair and the TURN TCP drops). The rules are tried against simulated links in
  `test/SIPSorcery.Softphone.UnitTest/PathTestSimTests.cs`: a fast path, a deep-buffered 1 Mbit/s
  uplink, a link too slow for the audio, random loss, TCP stalls, a metered end, a test stopped
  mid-ramp, and the INFO's size.
- **`Phone.cs`:** `Dial(…, test, relayOnly)`, ringing an incoming test (never offered to a plugin),
  `Recv-Info` on the INVITE and the 200, the results by INFO with `Info-Package` (469 for any other
  package, or ours on a call that isn't a test), *their phone can't do connection tests* when the
  answer turns the probe down, `TestAgain`, `StopTest`, `TestThroughRelay`, the runner stopped (with
  what it had) when the call ends, `MeteredNetwork` for the iPhone to fill in. `MediaRelay.HasNegotiatedVideo`
  leaves a probe-only video line out, so `NativeCallMedia` does too.
- **The page:** *Test the connection* in Recent's and People's details; the ringing card's *Connection
  test from Alice* with Accept; the test panel (`wwwroot/pathtest.js`) with the phases, a chart per
  direction (sent and arrived, the queue under it), Stop test, and the summary card with Copy summary,
  Test again and (WebRTC calls) Test through the relay; history entries marked as tests with their
  summary.

Where it differs from the design above:

- **The INFO carries the report without its 100 ms windows**, and without empty fields: about 740
  bytes rather than 30 KB, so it goes over UDP within RFC 3261's 1,300 bytes with its headers. The
  windows stay in this end's report.
- **Test again** works from either end: that end's next test starts, and the other end's starts on
  its hello, and takes its test id from it.
- **Test through the relay** ends the test call and places another, as a WebRTC call with Always
  relay on for it alone (`NetworkSettings.ForCall(forceRelay)`), so the other end accepts again.
- **A ramp stopped early** (Stop test, the call ending) reports what it reached, *at least …*, as one
  out of time does.

Not built yet: step 0; through Cloudflare over UDP and TCP (step 2's last part, not run);
`pathtests-<profile>.json` and People's last test; the Connection tab's section; the test's windows in
the saved diagnostics; Settings (*Accept tests from contacts*, light mode); the softphones' own
User-Agent (open question 8); the menu item's note for contacts not seen on a softphone (its tooltip
says it instead); the two-`RTPSession` loopback test; and all of step 3 (CallKit names an incoming
test as an ordinary call for now).

## Prior art, and what to borrow

- **libwebrtc's probing and GCC.** At the start of a call libwebrtc sends probe clusters (a few
  packets, padding on the RTX stream, at three and six times the starting rate) and works out the
  delivered rate from TWCC feedback, so it can start high without a long ramp. GCC then runs a
  delay-based estimator (inter-group delay variation through a trendline filter against an
  adaptive threshold) beside a loss-based one (down above 10% loss, up below 2%). Borrowed: packet
  groups (our bursts), the delay trend as the first sign of a queue, and the 2% and 10% loss bands
  (`VideoRate` already uses them). The probe clusters are what the test's result does for the
  next call's start.
- **TWCC and RFC 8888:** per-packet arrival feedback, so the sender does the analysis. The test's own
  feedback is a summary instead, with the receiver doing the analysis, since it has every packet.
- **iperf3 (UDP mode):** a fixed rate for a fixed time, with loss and jitter per interval. Borrowed:
  the per-interval report. Not its fixed rate, which needs the answer guessed in advance.
- **Cloudflare's speed test:** latency at rest and under load (its *loaded latency*), packet loss
  measured with WebRTC through its own TURN servers, and a verdict per use (streaming, gaming, video
  chat). Borrowed: loaded latency and the verdict in words. But it measures you to Cloudflare's edge,
  and its upload is TCP.
- **NDT7 (M-Lab):** a single TCP stream for 10 s each way, reporting throughput, the minimum round
  trip and retransmissions (from BBR's model: the bottleneck's rate is the most delivered, the path's
  delay is the least round trip). Our *peak delivered* and *round trip at rest* are those two numbers.
  Borrowed too: a fixed short duration, both directions, and keeping the raw data.
- **pathload (SLoPS)** and **pathrate:** the rate at which one-way delay starts to trend upward is
  the available bandwidth; packet-pair dispersion gives the capacity. The ramp is SLoPS with steps;
  the bursts give the dispersion.
- **Apple's `networkQuality`:** *responsiveness* in round trips per minute under working
  conditions. A friendlier way to say what bufferbloat costs, if wanted.

## The spike

A console program on this branch's library (`net10.0`, not in the repo) made two sessions on
loopback, each with PCMU audio and a video track whose only format is `x-sipsorcery-probe/90000` at
payload type 125. Side A sent 2,000 probe packets of 1,000 bytes with `SendRtpRaw` on the video
stream (bursts of ten every 10 ms) while both sent audio; side B counted them with
`OnRtpPacketReceived`, and A read B's RTCP for 12 s.

| Case | Offer and answer | Probes received | RTCP on the probe's SSRC | Library warnings |
|---|---|---|---|---|
| Plain RTP, both with the probe | Both `m=video … RTP/AVP 125` | 2,000 of 2,000, in order; audio unaffected | Loss 0%, jitter, round trip 0.5 ms | 2,000: one per packet, the depacketiser warning above |
| SDES-SRTP required, both | `RTP/SAVP 125` | 2,000, in order | The same | The same 2,000 |
| Plain RTP, far end with H.264 video only | Answer `m=video 0`: the line turned down; audio carried on | None: nothing was sent | Audio only | One saying the answer rejects the line, one saying sends are dropped while inactive |
| WebRTC (ICE, DTLS-SRTP, bundle), both | `UDP/TLS/RTP/SAVP 125`; connected in 185 ms | 2,000, in order | Loss 0%, round trip 1.3 ms | The same 2,000 |

So the library negotiates a format it doesn't know between two ends that both offer it, carries it
over every kind of call the softphones make, routes it by the video stream's SSRC (bundled too), and
reports on it in RTCP; and a phone that doesn't know it turns the line down without upsetting the
call. The one thing to fix is the warning per packet.

## Open questions

1. **A call of its own, or a test on a call that's up?** Recommended: its own call (it's what keeps
   the iPhone running, and what a push can wake it for); a test on a live call later.
2. **Does the other person have to answer?** Recommended: yes, it rings as *Connection test from Alice*,
   with a setting to accept tests from contacts without ringing (off by default). On the iPhone a
   pushed test call has to show CallKit's incoming call anyway; whether the app could answer it
   itself straight after is unchecked.
3. **Talk during the test?** Recommended: yes, the call's audio runs as usual (the people often need
   to talk: *I'm on 5G now, try again*), and it's part of the load a real call would have.
4. **The ceiling and budget:** 4 Mbit/s and about 5 MB at most, light mode (1.6 Mbit/s, about 1.5 MB)
   on metered networks. Right numbers?
5. **`Require` or not?** Recommended not, so tests work through PBXs and B2BUAs. Worth checking what
   sipsorcery.com's application server does with an unknown `Require` and with an INFO Package, before
   deciding.
6. **Should results change the next call by themselves** (video's starting rate, video off, Opus)?
   Recommended: the starting rate and *video off* yes, within the expiry; tell the user when a
   result was used.
7. **A reflector on sipsorcery.com** (`pathtest@sipsorcery.com`), to test your own link with no one
   else? It needs the probe code in sipsorcery-servers2, and the media through the server.
8. **The softphones' own User-Agent** (`SIPSorcery-Softphone/<version> (Windows|iOS)`): fine to send?
   It tells every server and phone which app and platform you use.
9. **The name:** *Test the connection* (used here), *Path test*, *Line test*? The Diagnostics tab
   is already called Connection.
10. **The library fix** (packets of a format with no depacketiser go straight to the application) as
    its own PR, ahead of the rest?
