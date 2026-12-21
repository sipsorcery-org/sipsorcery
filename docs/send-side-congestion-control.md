# Send-side congestion control – plan

How to make SIPSorcery estimate the bandwidth to the far end from the feedback it gets back, pace
its video to that estimate, and have its encoders keep within it. It was written on 21 December
2026 from master at `e08bec778`, for the "Bandwidth estimation #825" entry in
[issue 1226](https://github.com/sipsorcery-org/sipsorcery/issues/1226), and the send half of
[issue 381](https://github.com/sipsorcery-org/sipsorcery/issues/381) (Google congestion
control). Line numbers are as of that commit. Where something was found by reading code and not
by running it, it says so.

**Where it's got to** (21 December 2026): the receive side is done. PR #2111 gives each transport
one transport-wide sequence counter, offers the transport-wide-cc header extension, and sends
TWCC feedback. With it, Chrome's estimate of its bandwidth to SIPSorcery passes 3 Mbit/s in half
a second, against a flat 300 kbit/s without it (test/browser/TransportWideCCTests.cs). That
alone doesn't fix the slow 1080p ramp issue 381 reported: Chrome and Edge still took 42 s to send
1920 wide, because they pick their first resolution from their start bitrate and step up a size
at a time. Told a start bitrate, they send 1920 wide at once ([step 0](#5-steps)). PR #2113
routes RTCP feedback to its stream when the sender's SSRC is unknown. The send side is
planned here; nothing is started.

## Summary

- **Why.** SIPSorcery sends whatever its encoders produce, at the moment they produce it. It has
  no estimate of the path, doesn't slow down when the path narrows, and sends a key frame as one
  burst. RFC 8834 §7.1 says WebRTC endpoints "MUST implement the RTP circuit breaker algorithm"
  and "MUST also implement congestion control", and that `b=AS`/`b=CT` lines from the peer "MUST
  be followed". SIPSorcery does none of the three.
- **The rule.** As for the [SDP](sdp-negotiation-refactor.md), [ICE](ice-turn-refactor.md) and
  [simulcast](simulcast-send.md) plans, the standard wins where it conflicts with today's
  behaviour. Here the standards are thin ([1.1](#11-whats-a-standard-and-what-isnt)): the
  circuit breaker (RFC 8083), the WebRTC requirements (RFC 8834, RFC 8836), one feedback format
  (RFC 8888) and the SDP bandwidth lines (RFC 8866, RFC 3890) are RFCs; the algorithm (GCC), the
  feedback browsers use (TWCC) and REMB are expired drafts. So the algorithm follows the GCC draft,
  and where the draft and libwebrtc differ, [1.8](#18-where-the-standards-leave-a-choice) says
  which way and why.
- **What.**
  1. **A send history per transport.** Each packet's transport-wide sequence number, size and
     send time, recorded as it goes to the socket, so feedback can be matched to what was sent
     ([3.2](#32-the-send-history)).
  2. **The estimate.** It is delay-based (GCC draft §5: grouping, a delay filter, an adaptive
     over-use threshold and AIMD rate control) and loss-based (§6). The target is the lower of
     the two. It is capped by the far end's REMB and its `b=AS`/`b=TIAS` lines, and started
     quickly by probing ([3.4](#34-the-estimate)).
  3. **A pacer** that sends video at a multiple of the estimate, so a key frame is spread out
     ([3.5](#35-the-pacer)).
  4. **The encoders.** An event on `RTPSession`, and an optional bitrate interface in
     SIPSorceryMedia.Abstractions that encoders and sources implement. `VoIPMediaSession` applies
     the estimate to its video source ([3.6](#36-from-the-estimate-to-the-encoders)).
  5. **The RFC 8083 circuit breaker** ([3.8](#38-the-circuit-breaker)).
  6. **Then:** `TWCCBitrateController` marked obsolete, the softphone's `VideoRate` moved onto
     the estimate, and RFC 8888 feedback.
- **What it isn't.** Splitting the estimate among simulcast layers (the
  [simulcast plan](simulcast-send.md#4-bandwidth-estimation) waits for this one), resolution and
  frame-rate scaling in the library ([open question 8](#8-open-questions)), ECN and L4S, NADA or
  SCReAM, and sending REMB as a receiver.
- **Order.** Twelve PRs ([section 5](#5-steps)):
  1. Small receive-side gaps. The 1080p check #381 asked for is done.
  2. A network emulator for tests.
  3. The send history.
  4. A loss-based estimate with its caps and the public event.
  5. The encoder interface.
  6. The delay-based estimate.
  7. The pacer.
  8. Probing.
  9. The circuit breaker.
  10. Interop and defaults.
  11. The softphone.
  12. RFC 8888.

  RTX is a later, optional step. Each step is usable on its own: from step 3 an application gets
  an estimate, and from step 4 its encoder follows it. `MediaStream` is already 3,332 lines over its three files and
  `RTPSession` 4,245, so the new code goes in new classes under
  src/SIPSorcery/net/RTP/CongestionControl/, and those two grow by about 60 lines each.

## 1. The standards

The clauses below were checked against the RFC and draft text, except libwebrtc's, which is its
source code (1.7).

### 1.1 What's a standard and what isn't

| Document | Status | What it gives this plan |
|---|---|---|
| RFC 8834, "Media Transport and Use of RTP in WebRTC" | Standards Track | The MUSTs: congestion control, the circuit breaker, following `b=AS`/`b=CT` (§7) |
| RFC 8083, "Circuit Breakers for Unicast RTP Sessions" | Standards Track | The circuit breaker (§4) |
| RFC 8836, "Congestion Control Requirements for Interactive Real-Time Media" | Informational | What a controller should do (§2) |
| RFC 8888, "RTCP Feedback for Congestion Control" | Standards Track | A feedback format, per SSRC |
| RFC 8866 §5.8, RFC 3890 | Standards Track | `b=AS`, `b=CT`, `b=TIAS` |
| draft-ietf-rmcat-gcc-02, "A Google Congestion Control Algorithm" | Expired (would have expired 9 January 2017); its header says Informational, the datatracker Experimental | The algorithm |
| draft-holmer-rmcat-transport-wide-cc-extensions-01 | Expired individual draft | The TWCC header extension and feedback (done, PR #2111) |
| draft-alvestrand-rmcat-remb-03 | Expired individual draft, "no formal standing" | REMB, which some SFUs send |
| libwebrtc's goog_cc | Source code | What browsers actually run against TWCC feedback |

### 1.2 RFC 8834 §7 and RFC 8836

| Clause | What it says |
|---|---|
| RFC 8834 §7 | WebRTC endpoints "MUST ensure that the RTP traffic they generate can adapt" to the capacity available. |
| RFC 8834 §7.1 | Endpoints "MUST implement the RTP circuit breaker algorithm" of RFC 8083, and "MUST also implement congestion control": the circuit breaker "cannot be considered a substitute for congestion control". |
| RFC 8834 §7.1 | Bandwidth limits signalled in SDP `b=AS:` or `b=CT:` lines "received from the peer, MUST be followed when sending RTP packet streams". A receiving endpoint "SHOULD signal its bandwidth limitations". |
| RFC 8834 §7.2 | Interworking with RTP/AVP or AVPF systems, an endpoint "MUST ensure that they keep within the RTP circuit breaker constraints". |
| RFC 8836 §2 | Requirements 1 to 11, among them: as low a delay as possible (1); fair to other flows, TCP included, and not starving TCP (2, 3); adapting quickly at the start (4); stable when streams stop and start (5); merging what's known across the streams sharing a bottleneck (6); feedback over RTCP with an AVPF profile (8); treating lost feedback as a possible sign of over-use (10). |

### 1.3 The circuit breaker (RFC 8083)

| Clause | What it says |
|---|---|
| §4.1, RTCP timeout | No RTCP report for "at least three times its deterministic RTCP reporting interval": the sender "SHOULD cease transmission". |
| §4.2, media timeout | MEDIA_TIMEOUT consecutive reports showing the stream isn't getting through: the sender "SHOULD cease transmission". "The RECOMMENDED value for k is 5 reports." |
| §4.3, congestion | The sender "MUST record the value of the fraction lost field" and "MUST calculate the average fraction lost over the last CB_INTERVAL reporting intervals", where CB_INTERVAL gives "at least three RTCP reports, ten round trip times". It compares its rate with X from the simplified TCP equation, X = s / (Tr·√(2bp/3)), with b = 1 recommended. If the rate "is more than 10 * X", the circuit breaker is triggered: the sender "SHOULD cease transmission", or "MAY first reduce its sending rate by this factor". If it triggers again over the next CB_INTERVAL, the sender "MUST then cease transmission". |
| §4.4, media usability | A sender "SHOULD monitor the reported packet loss and delay", and stop if the media has stayed unusable for a significant time. |
| §4.5, ceasing transmission | What ceasing means "depends on the application". Flows stopped by it "SHOULD NOT be restarted automatically" unless the congestion is known to have gone, and a sender "MUST rate limit attempts to restart a flow on the same 5-tuple". |
| Abstract, §1 | It "does not propose a congestion control algorithm"; it's "a protection mechanism of last resort". |

### 1.4 The GCC draft (draft-ietf-rmcat-gcc-02)

| Section | What it says |
|---|---|
| §2, §3 | Two variants. The transport-wide one runs both controllers at the sender from per-packet feedback: "once per received video frame or at least once every 30 ms", or up to 100 ms. The REMB one runs the delay-based controller at the receiver. The sending rate is "the minimum between As_hat and A_hat", the loss-based and delay-based estimates. |
| §4, "Sending Engine" | A pacer sends a group of packets every burst_time; "RECOMMENDED value for burst_time is 5 ms". |
| §5.1, §5.2 | The inter-group delay variation d(i) = t(i) − t(i−1) − (T(i) − T(i−1)), from each group's last packet's arrival and send times. Packets sent within burst_time form a group; a packet arriving within burst_time of the last with d(i) < 0 joins it. Out-of-order packets are ignored. |
| §5.3, the arrival-time filter | A scalar Kalman filter on d(i): q "RECOMMENDED equal to 10^-3", e(0) = 0.1 (§5.6), the noise variance tracked with chi "in the interval [0.1, 0.001]", and outliers clipped at 3σ. |
| §5.4, the over-use detector | Over-use when the estimate m(i) is above del_var_th for "at least overuse_time_th milliseconds" (10 ms), and m(i) isn't falling; under-use below −del_var_th. The threshold adapts: K_u = 0.01, K_d = 0.00018, starting at 12.5 ms and clamped to [6, 600]. |
| §5.5, the rate controller | States Increase, Decrease and Hold (its table). Multiplicative increase of at most 8% a second, η = 1.08^min(Δt/1 s, 1). Additive increase near convergence, over a response time of 100 ms + RTT, assuming 30 fps and 1200-byte packets. Decrease to β·R_hat, with β = 0.85, where R_hat is the received rate over a 0.5 to 1 s window. The estimate is kept below 1.5·R_hat. |
| §6, loss-based control | On each feedback: loss above 10%, As_hat ×= (1 − 0.5p); loss under 2%, As_hat ×= 1.05; between, unchanged. |
| §7, interoperability | A peer without the extensions: the sender uses RTCP loss and RTT, and "The delay-based controller should be left disabled". |
| — | Nothing on padding, probing, or the start rate. |

### 1.5 The feedback formats

| Clause | What it says |
|---|---|
| TWCC draft §2.1, §2.2 | One counter for every stream on the transport, "incremented by 1 for each packet being sent over the same socket". Nothing about retransmissions. |
| TWCC draft §3 | "The sender keeps a map of in-flight packets", and looks each up by its sequence number when feedback arrives. The receiver "is recommended" to send feedback "for every frame received", or less often on a slow uplink. |
| transport-wide-cc-02 (libwebrtc's README) | An optional request element: "Feedback is sent only on request by the sender", for a number of packets of history. Experimental. |
| RFC 8888 §3.1 | RTPFB (PT 205) FMT 11. One report block per SSRC (`begin_seq`, `num_reports`), each packet's R bit, ECN and arrival time offset in 1/1024 s, and a Report Timestamp from the NTP clock. It "SHOULD include a report block for every active SSRC". |
| RFC 8888 §4, §5 | No fixed interval; "once per frame" is an upper bound, and 50 to 200 ms works. A sender's algorithm "MUST specify" what it does when feedback is lost, and "SHOULD rapidly reduce" its rate after several are lost in a row. |
| RFC 8888 §6 | `a=rtcp-fb:* ack ccfb`, wildcard payload type only. Of alternatives with "substantially the same semantics", an answer "SHOULD include only one". |
| RFC 8888 §8 | Discusses transport-wide feedback as the alternative: per-SSRC repair and adaptation are "more difficult" with it. |

### 1.6 The bandwidth limits

| Clause | What it says |
|---|---|
| RFC 8866 §5.8 | `b=AS` is "the application's concept of maximum bandwidth", for "a single media at a single endpoint"; `b=CT` is "a total bandwidth figure for all the media at all endpoints". Both are in kilobits per second, "including the transport and network-layer, but not the link-layer, overhead". |
| RFC 3890 §6.2 | `b=TIAS` is "an integer bit-rate value in bits per second", "without counting IP or other transport layers"; only the RTP payload counts. Primarily for the media level. An implementation "SHOULD ignore the 'AS' value and use 'TIAS' instead when both are present". |
| RFC 3890 §6.3, §6.4 | `a=maxprate` is the most packets per second; with it, payload rate plus per-packet overhead gives "the absolute maximum the media stream may use". |
| REMB draft §2 | PSFB (PT 206) FMT 15, "REMB", a bitrate as exponent and mantissa, and the SSRCs it covers. A sender "SHALL" keep "the total bit rate sent on the RTP session" at or below it. `a=rtcp-fb:<pt> goog-remb`. |

### 1.7 What browsers run (libwebrtc, not a standard)

Read from libwebrtc's main branch, modules/congestion_controller/goog_cc, modules/pacing and
modules/rtp_rtcp, on 21 December 2026, and not run:

- **The delay filter.** A `TrendlineEstimator`, a linear regression over the last 20 smoothed
  delay samples (smoothing 0.9, gain 4), in place of the draft's Kalman filter. The goog_cc
  directory has no Kalman filter. Its adaptive threshold uses k_up 0.0087 and k_down 0.039,
  starting at 12.5 ms and clamped to [6, 600], and over-use is signalled after 10 ms.
- **Grouping.** 5 ms groups, with the draft's burst rule capped at 100 ms.
- **AIMD.** β = 0.85, applied to the acknowledged throughput; increase of 1.08 a second; additive
  near convergence (a response time of 2 × (RTT + 100 ms), 30 fps, 1200-byte packets); a cap of
  1.5 × throughput + 10 kbit/s; an RTT of 200 ms until one is measured.
- **Loss-based.** The classic rule has the draft's thresholds (2% and 10%) but a different
  increase (8% of the lowest target in the last second, plus 1 kbit/s). A newer "v2" is on by
  default.
- **Probing.** At the start, bursts at 3× and 6× the start bitrate, then doubling. More probes
  when the application raises its maximum, and after a large drop.
- **Pacing.** Audio isn't paced by default. The pacing factor wasn't found in the files read.
- **Numbering.** Every packet, retransmissions included, gets its transport-wide number at
  egress, as it goes to the socket.
- **The start rate.** The browser tests measured it: Chrome's estimate with no feedback stays at
  300 kbit/s. Chrome and Edge also pick their first resolution from it, so it decides how soon
  they send full resolution more than the estimate does (step 0). `x-google-start-bitrate`,
  Chrome's own fmtp parameter, sets it.

### 1.8 Where the standards leave a choice

1. **The delay filter: the draft's Kalman filter, or libwebrtc's trendline.** Neither is a
   standard. The draft is the only written specification; the trendline is what browsers run
   against the same feedback, and its constants differ because it filters a different signal.
   Suggest the trendline, behind an internal interface so the Kalman filter can be tried against
   the same tests ([open question 1](#8-open-questions)).
2. **Loss-based: the draft's §6 or libwebrtc's v2.** Suggest the draft: it's written down and
   short. v2 is a larger, field-trial-tuned model ([open question 2](#8-open-questions)).
3. **Retransmissions.** The TWCC draft doesn't say whether a retransmission gets a new number;
   libwebrtc gives it one. Here a retransmission keeps its packet's number
   ([3.2](#32-the-send-history)), because renumbering it would need it protected again under the
   same SRTP index with a different header. That reuses the nonce under AEAD-GCM, which
   SIPSorcery offers ahead of AES-CM (DtlsSrtpClient.cs:87–92). RTX (RFC 4588) gives a
   retransmission its own SSRC and sequence number and avoids that; it's a later step if wanted
   ([open question 6](#8-open-questions)).
4. **Probing.** The draft says nothing; libwebrtc probes. Without probes, 8% a second takes about
   28 s to get from 300 kbit/s to 2.5 Mbit/s: Chrome with no feedback held 300 kbit/s for 9 s,
   then climbed to 2.1 Mbit/s by 35 s (step 0). So the plan probes, with padding-only RTP
   packets on the video SSRC (RFC 3550 §5.1) where there isn't enough media
   ([open question 5](#8-open-questions)).
5. **Which caps apply.** RFC 8834 makes `b=AS`/`b=CT` a MUST. RFC 3890 prefers `b=TIAS` when both
   are there. REMB is a draft's SHALL. All three cap the target; TIAS wins over AS for the same
   media.

## 2. Where things are now

### 2.1 The code

| Class | Lines | What it has to do with this plan |
|---|---|---|
| `MediaStream` (MediaStream.cs 2,406, MediaStream.LossFeedback.cs 687, MediaStream.TransportWideCC.cs 239) | 3,332 | The send path: headers, the transport-wide element, SRTP, the resend buffer, the socket; the TWCC feedback it sends |
| `VideoStream` | 851 | The packetisers, all calling `SendRtpRaw` per packet |
| `AudioStream` | 415 | The same for audio |
| `RTPSession` | 4,245 | RTCP routing; the events applications see |
| `RTPChannel` | 559 | The socket; owns the transport's `TransportWideCC` (100) |
| `TransportWideCC`, `TransportWideCCFeedbackBuilder` | 51, 275 | The counter and the receive side (PR #2111) |
| `RTCPTWCCFeedback`, `RTCPFeedback`, `RTCPCompoundPacket` | 506, 1,042, 367 | TWCC and REMB parsing |
| `RTCPSession` | 802 | Reports, RTT, the no-activity timeout |
| `RtpPacketResendBuffer` | 109 | The NACK resend buffer |
| `SrtpContext` | 1,565 | SRTP protection |
| `TWCCBitrateController` | 259 | An earlier attempt, unused (2.6) |
| `VoIPMediaSession` | 485 | Wires sources to the session |
| Softphone `VideoRate`, iOS `NativeSend` | 198, 561 | The softphone's own adaptation (2.6) |

### 2.2 The send path

Found by reading.

1. **Video.** `RTPSession.SendVideo` (RTPSession.cs:3245–3301) goes to `VideoStream.SendVideo`
   (VideoStream.cs:592), and the codec's packetiser loops straight into `MediaStream.SendRtpRaw`
   once per packet (VP8 401, VP9 450, AV1 507, H.264 218): 1200-byte payloads at most
   (`RTP_MAX_PAYLOAD`, RTPSession.cs:70). All of it runs on the caller's thread, the encoder's.
   Nothing queues.
2. **Audio.** `AudioStream.SendAudioFrameCore` (AudioStream.cs:160) to `SendRtpRaw` (206), on the
   caller's thread too. `AudioFramePacer` paces frame production, not packets.
3. **The header.** `SendRtpRaw` takes the RTP sequence number (MediaStream.cs:1055) and calls
   `CreateSendHeader` (1056). That takes the transport-wide number there and then
   (`GetTransportWideCCElementToSend`, MediaStream.TransportWideCC.cs:126, and
   `TransportWideCC.NextSequenceNumber`, TransportWideCC.cs:50).
4. **The tail.** `SendRtpBuffer` (MediaStream.cs:1219) does SRTP protection (1226), adds the
   protected bytes to the resend buffer (1242), calls `SendOnRtpChannel` (1246) and records the
   send for the sender report (1247). `RTPChannel.Send` (RTPChannel.cs:285) calls `BeginSendTo`
   (341). Its result, and any `SocketError`, isn't looked at.
5. **So:** the transport-wide number is taken before protection, in the header that's protected,
   and nothing records when or how big each numbered packet was on the wire. The size is known
   after protection (1238).
6. **Resends.** `ResendLostPackets` (1283) sends the stored protected bytes again: the same RTP
   and transport-wide numbers, the same SRTP index. There's no RTX: rtx is only recognised in
   SDP (SDPAudioVideoMediaFormat.cs:246).
7. **FEC.** ULPFEC repair packets (RtpUlpfecEncoder.cs:355–359) carry no header extensions, so
   no transport-wide number.
8. **TURN over TCP** has the only send queue (`TurnTcpSendQueue`, 100 ms or 256 KB,
   RtpIceChannel.cs:193, 216).

### 2.3 What comes back

- **TWCC feedback** is parsed (RTCPCompoundPacket.cs:342–344) and used only to find the stream
  (RTPSession.cs:4019). Nothing reads it.
- **REMB** is parsed (RTCPFeedback.cs:319–347) and falls through the feedback loop
  (RTPSession.cs:3668–3693). An application sees both only in `OnReceiveReport`.
- **Loss and RTT.** Reception reports for our SSRC give fraction lost, and the RTT from LSR and
  DLSR (`RTCPSession.UpdateRoundTripTime`).
- **`b=TIAS`** at the media level is parsed into `SDPMediaAnnouncement.TIASBandwidth`
  (SDPMediaAnnouncement.cs:186). `b=AS` and `b=CT` stay as strings in `BandwidthAttributes`
  (188, SDP.cs:162). `MediaStreamTrack.MaximumBandwidth` is written to our SDP as TIAS
  (SipSdpProfile.cs:83–85), but nothing sets it from the remote description. Nothing limits
  sending.
- **Timeouts.** `RTCPSession` raises `OnTimeout` after 6 × 5 s with nothing received, RTP or
  RTCP (RTCPSession.cs:61, 64, 127, 586–600).

### 2.4 The encoders

| Encoder | Bitrate while running |
|---|---|
| VP8 port (`VP8Codec`, `Vp8NetVideoEncoderEndPoint`) | None: no rate control. `BaseQIndex` (0–127) is read each frame (VP8Codec.cs:94, 419) |
| VP9 port (`VP9Codec`) | `TargetBitrateKbps` (VP9Codec.cs:166), from the next frame |
| H.264 port (`H264Codec`) | `TargetBitrateKbps` (H264Codec.cs:162). Educational, not packaged |
| AV1 (`AV1VideoEncoder`) | `TargetBitrateKbps` (AV1VideoEncoder.cs:79) |
| `FFmpegVideoEncoder` | `SetBitrate` (589) rebuilds the encoder on the next frame; `AdjustStream` (1106) changes it in place and has no callers |

`IVideoEncoder` and `IVideoSource` (SIPSorceryMedia.Abstractions, in this repo) have
`ForceKeyFrame` but no bitrate member. The sources that own an encoder (`VideoTestCardSource`,
`VideoTestPatternSource`, `FFmpegVideoSource`, `WindowsVideoEndPoint`) keep it private, so only
`ForceKeyFrame` reaches it. `VoIPMediaSession.KeyFrameRequested` (VoIPMediaSession.cs:200–218)
already passes key frame requests to its sources: the bitrate goes the same way.

Package validation runs only on the SIPSorcery package (SIPSorcery.csproj:123–124, baseline
10.0.22). An optional new interface in Abstractions breaks no implementer; a new member on an
existing interface would (CP0006, as for `IRTCPeerConnection` in CompatibilitySuppressions.xml).

### 2.5 Clocks and timers

- `MediaStream` takes its FEC and TWCC feedback timers from `_fecReceiveTimerFactory`, set by
  tests through `SetFecReceiveTiming` (MediaStream.cs:305). `FecTestClock`
  (test/unit/net/RTP/FEC) gives tests a manual clock that fires due timers in order. The pacer
  and the estimator use the same pattern.
- `System.Threading.Timer` ticks at the system timer's resolution, typically 15.6 ms on Windows
  (not measured here). The pacer can't rely on 5 ms ticks ([3.5](#35-the-pacer)).

### 2.6 What adapts today

- **`TWCCBitrateController`** (src/SIPSorcery/core). It averages TWCC receive deltas and loss
  over a second and steps a bitrate down by 0.5 or 0.85, or up by 20 kbit/s. It has no send
  times, so it can't measure queuing delay. Nothing uses it (src/Softphone/docs/bandwidth-test.md:74
  mentions it).
- **The softphone's `VideoRate`** (src/Softphone/shared/VideoRate.cs). It takes RTCP fraction
  lost, RTT and the encoder's measured rate, and gives a bitrate (100 to 1,500 kbit/s, starting
  at 300), a scale, a frame rate and a pause flag. Only the iOS app uses it (NativeSend.cs:175–229,
  290), applying it to VideoToolbox. It has no unit tests.
- **No example** changes a running encoder's bitrate.

## 3. The design

### 3.1 The parts

```
 encoder ─► VideoStream ─► MediaStream ─────► RtpPacer ─────────► TransportSender ─► socket
            packetise      RTP header,        queue per           transport-wide #,
                           RTP sequence #     transport, sends    SRTP, send history
                                              at k × target       (one per RTPChannel)
                                                 ▲ pacing rate
 RTCP in ─► RTPSession ─► CongestionController ─┴─► BandwidthEstimate ─► RTPSession.OnBandwidthEstimate
 TWCC, REMB,              (one per transport)                             VoIPMediaSession ─► encoder
 RR, b= lines             history match, delay, loss, caps, probes                              (optional interface)
```

All of it is internal, in src/SIPSorcery/net/RTP/CongestionControl, except the options, the
estimate and the event (3.6). One `CongestionController`, `TransportSender` and `RtpPacer` per
`RTPChannel`, held by its `TransportWideCC`: with BUNDLE that's one for the session, and
without it one per stream.

### 3.2 The send history

- **Numbering moves to the send.** `CreateSendHeader` writes the transport-wide element with a
  placeholder and records its offset. `TransportSender.Send` then:
  1. takes the next number and writes it in;
  2. protects the packet (moved from `SendRtpBuffer`);
  3. stores it in the resend buffer;
  4. hands it to the channel;
  5. records the number, the size on the wire, the SSRC, the time from the transport's
     `Stopwatch` clock, and what kind of packet it is: media, padding or probe.

  One lock per transport covers these steps, so numbers go out in order across audio and video
  threads. SRTP already locks per context, so the cost is a short hold.
- **The history** is a ring of entries indexed by number, kept for 2 s or 8,192 packets,
  whichever is less. That's enough for feedback every 100 ms plus a long RTT.
- **Resends keep their number** (1.8 item 3). `ResendLostPackets` sends the stored bytes as
  today, and marks the entry. When feedback reports a marked packet as received, it can't tell
  which copy arrived, so the packet counts towards the acknowledged rate and the loss, but not
  the delay filter.
- **Unchanged on the wire:** the first sending of every packet is byte for byte what it is now.
  The audio and video goldens prove it.

### 3.3 Feedback in

- **TWCC.** `RTPSession.OnReceiveRTCPPacket` gives the compound packet's `TWCCFeedback` to the
  stream's transport's controller (about 10 lines; the routing is PR #2113's).
  `TransportFeedbackAdapter` matches each status to the history and gives a list of results:
  send time, size, kind, and arrival time or lost. It handles the reference time wrapping, the
  feedback count (a gap is lost feedback: RFC 8836 req. 10, RFC 8888 §5), and repeated reports
  of a packet.
- **Receiver reports.** Fraction lost and RTT per stream go to the controller, for the
  loss-based estimate when there's no TWCC (GCC §7) and for the circuit breaker.
- **REMB.** A REMB whose SSRCs are ours caps the transport's target until a newer one says
  otherwise.
- **SDP limits.** When the remote description is applied, each m-line's `b=TIAS`, else `b=AS`,
  and the session's `b=CT`, become caps in bits per second.
  - `b=AS` and `b=CT` include IP and UDP overhead.
  - `b=TIAS` doesn't, so per-packet overhead × `a=maxprate` (or the measured packet rate) is
    added (RFC 3890 §6.4).
  - The transport's cap is the sum over its streams, then `b=CT`.

### 3.4 The estimate

| Part | Class | From | Lines |
|---|---|---|---|
| Group packets, inter-group delay | `InterArrivalGrouping` | GCC §5.1, §5.2; libwebrtc's 100 ms burst cap | ~150 |
| Delay filter | `TrendlineEstimator` (or `KalmanArrivalFilter`) | libwebrtc (GCC §5.3) | ~180 |
| Over-use detector, adaptive threshold | `OveruseDetector` | GCC §5.4, constants per filter | ~120 |
| AIMD rate control | `AimdRateControl` | GCC §5.5 | ~300 |
| Acknowledged rate (R_hat) | `AcknowledgedBitrateEstimator` | GCC §5.5, a 0.5 to 1 s window | ~120 |
| Loss-based | `LossBasedEstimator` | GCC §6 | ~150 |
| Probes | `ProbeController`, `ProbeResultEstimator` | libwebrtc | ~250, ~150 |
| Combine, cap, clamp | `SendSideBandwidthEstimator` | GCC §2 (the minimum); caps (3.3) | ~250 |
| The transport's entry point | `CongestionController` | — | ~300 |

- **The target** is min(delay-based, loss-based), then capped by REMB and the SDP limits, then
  clamped to the application's min and max (3.6). It's updated on each feedback, and at least
  once every response time (100 ms + RTT, GCC §5.5) when feedback stops. It starts at 300 kbit/s,
  Chrome's start, unless the options say otherwise.
- **Without TWCC** (a SIP call, a peer that doesn't negotiate it): loss-based only, from receiver
  reports, plus the caps (GCC §7).
- **Lost feedback.** Several feedback intervals with nothing back while sending halves the target
  (RFC 8888 §5, RFC 8836 req. 10).
- **Probing** (1.8 item 4).
  - At the start, a cluster at 3× then 6× the start rate, each ~15 ms of packets, built from
    queued media and padding-only packets on the video SSRC (RFC 3550 §5.1).
  - The probe result is the received rate over the cluster, from the feedback. It lifts the
    delay-based estimate unless over-use was seen.
  - More probes when the application raises its maximum, and after a large drop recovers, as
    libwebrtc does.
  - No probing without TWCC, since there'd be nothing to measure it with.

### 3.5 The pacer

- **What goes through it.** Video packets, resends and probes, per transport. Audio and RTCP
  don't: they go straight to `TransportSender`, as libwebrtc's audio does by default.
- **Order.** Resends first, then media in the order sent, then padding.
- **The rate.** The pacing rate is a factor times the target ([open question 4](#8-open-questions)),
  or the probe rate during a probe.
- **Budget, not ticks.** Each wake works out what's due from the elapsed time and sends it, so a
  coarse timer only sets the burst size. A 15.6 ms tick at a 5 Mbit/s pacing rate is about 10
  KB, eight 1200-byte packets, against a whole key frame today.
- **The thread.** One pacer thread for the process, serving every transport's queue and sleeping
  until the earliest one is due. Not a thread per transport, and not the thread pool, where
  `Timer` callbacks queue behind other work ([open question 3](#8-open-questions)).
- **A full queue.** When the queue holds more than 2 s at the pacing rate, the pacer raises its
  rate to drain it, and the controller lowers the target so the encoder catches up. Packets aren't
  dropped.
- **What changes for callers.** `SendVideo` returns once its packets are queued, not sent. The
  socket send was already asynchronous (2.2 item 4), so no error is lost. On close the queue is
  dropped.
- **When it's off,** packets go straight to `TransportSender` from the caller's thread, as today.

### 3.6 From the estimate to the encoders

The public API, all new:

```csharp
// SIPSorcery: what an application sets.
public class CongestionControlOptions
{
    public bool Enabled { get; set; }                // see open question 9
    public bool Pacing { get; set; } = true;          // when Enabled
    public bool ApplyToSources { get; set; } = true;  // VoIPMediaSession only
    public int MinBitrate { get; set; } = 30_000;     // bits per second
    public int StartBitrate { get; set; } = 300_000;
    public int MaxBitrate { get; set; } = 10_000_000;
}

// SIPSorcery: what it gets.
public sealed class BandwidthEstimate
{
    public int TargetBitrate { get; }                // the whole transport, bits per second
    public int VideoBitrate { get; }                 // this stream's share, for the encoder
    public double LossFraction { get; }
    public TimeSpan RoundTripTime { get; }
    public BandwidthLimitedBy LimitedBy { get; }     // Delay, Loss, Remb, Sdp, Probe, Application
}

// RTPSession gains:
public CongestionControlOptions CongestionControl { get; }
public event Action<int, SDPMediaTypesEnum, BandwidthEstimate> OnBandwidthEstimate;  // stream index, kind

// SIPSorceryMedia.Abstractions: optional, for encoders and for sources that own one.
public interface IVideoBitrateControl
{
    void SetTargetBitrate(int bitsPerSecond);
}
```

- **The share.**
  - The target, less the audio streams' measured send rate and the per-packet overhead (RTP,
    extensions, SRTP tag, UDP/IP), is split equally among the sending video streams, each
    capped by its own `b=` limit.
  - The event is raised for each video stream when its share moves by more than 5%, and at
    least once a second.
  - Simulcast's layer split comes later and replaces the equal split for a stream with
    encodings ([simulcast plan](simulcast-send.md#4-bandwidth-estimation)).
- **`VoIPMediaSession`.** When `ApplyToSources` is on, it calls `SetTargetBitrate` on its video
  source if the source implements `IVideoBitrateControl`. That's beside `KeyFrameRequested`, which
  already reaches the sources the same way.
- **Who implements it.**
  - The VP9, H.264 and AV1 encoders set `TargetBitrateKbps`.
  - `FFmpegVideoEncoder` calls `AdjustStream`, which changes the running encoder, rather than
    `SetBitrate`, which rebuilds it.
  - `VideoTestCardSource`, `VideoTestPatternSource`, `FFmpegVideoSource` and
    `WindowsVideoEndPoint` forward to their encoder when it implements the interface.
  - **The VP8 port** has no rate control (2.4). It gets a small one: after each frame, `BaseQIndex`
    moves a step towards the size the target allows per frame (~80 lines in
    `Vp8NetVideoEncoderEndPoint`). That's not as good as a real rate controller, but bounded.
- **`IVideoEncoder` and `IVideoSource` are left alone** (2.4).

### 3.7 Without the far end's help

| The far end | What runs |
|---|---|
| Negotiates the TWCC extension and `transport-cc` (browsers) | Everything |
| Sends REMB, no TWCC (some SFUs) | Loss-based from receiver reports, capped by REMB; no probing |
| Neither (most SIP) | Loss-based from receiver reports, the `b=` caps, the circuit breaker |
| No RTCP at all | The circuit breaker's RTCP timeout only (RFC 8083 §4.1) |

### 3.8 The circuit breaker

`RtpCircuitBreaker` (~300 lines), one per sending stream, fed by receiver reports for our SSRC:

- **§4.1:** no report about our stream for 3 × the deterministic interval (at least 15 s).
- **§4.2:** five reports in a row with the extended highest sequence number not moving while we
  send.
- **§4.3:** the average fraction lost over CB_INTERVAL against X, the TCP rate. Over 10 × X,
  the stream's share is cut by 10 (the MAY), and if it trips again, sending stops.
- **When it trips:**
  - The stream stops sending media, and `RTPSession.OnCircuitBreakerTripped(index, kind, reason)`
    is raised.
  - The application can resume it. It isn't resumed automatically (§4.5 SHOULD NOT), and resumes
    are limited to one a minute on the same 5-tuple (§4.5's MUST rate limit).
  - Whether a library should stop sending by itself is [open question 7](#8-open-questions).
- **The existing `RTCPSession` timeout (2.3) stays as it is:** it's about the session being
  dead, not about our stream getting through.

### 3.9 RFC 8888

- **Sending feedback.** `CcfbFeedbackBuilder` makes RFC 8888 reports per SSRC from the arrivals
  `MediaStream` already timestamps, keyed by SSRC and RTP sequence number rather than transport
  number. `RTCPCcfbFeedback` writes and reads the packet.
- **Using feedback.** The history is also indexed by SSRC and RTP sequence number, and
  `TransportFeedbackAdapter` takes either format, so the estimator doesn't know which one it got.
- **SDP.** Answer `a=rtcp-fb:* ack ccfb` when offered, and offer it alongside the TWCC extension.
  An answer keeps only one of the two (RFC 8888 §6). Which one we prefer is
  [open question 10](#8-open-questions); whether browsers offer it is for step 12 to find out.

### 3.10 The softphone and `TWCCBitrateController`

- **`VideoRate`.**
  - It takes the library's `VideoBitrate` as its bitrate when one is raised, and keeps its own
    loss and RTT rule as the fallback for SIP calls without TWCC.
  - Its resolution and frame-rate steps stay and are driven from the bitrate.
  - `NativeSend` subscribes to `OnBandwidthEstimate` in place of working it out from
    `OnReceiveReport`.
  - Unit tests for `VideoRate`, which has none.
  - A fresh connection test result, which already sets where the next call starts
    (src/Softphone/docs/bandwidth-test.md, "Feeding the next call"), becomes
    `CongestionControl.StartBitrate`: probing then starts from a measured rate.
- **`TWCCBitrateController`** gets `[Obsolete]`, pointing at `OnBandwidthEstimate`. Removing it is
  a breaking change the user decides on (package validation).

## 4. Interaction with the other plans

- **Simulcast** ([simulcast-send.md](simulcast-send.md)).
  - Its `RtpEncodingSender` builds headers per encoding; `TransportSender` numbers, protects and
    sends for the transport. They meet at `SendRtpBuffer`, whichever lands first.
  - Simulcast's open question 8, the encoder bitrate interface, is this plan's `IVideoBitrateControl`.
  - Its "waits for it" list (dividing the estimate among layers, REMB caps, pacing) is this plan's
    output.
- **ICE/TURN** ([ice-turn-refactor.md](ice-turn-refactor.md)). A relayed transport's overhead
  (TURN channel data, 4 bytes, or a Send indication) is per packet and goes into the overhead in
  3.6. TURN over TCP has its own queue (2.2 item 8), which the pacer keeps short.

## 5. Steps

Each step is one PR. Until step 9 everything new is off unless `CongestionControl.Enabled` is set
([open question 9](#8-open-questions)), except where marked.

| Step | What | Size | Behaviour change |
|---|---|---|---|
| 0 | Audio `transport-cc` (the 1080p check is done) | S | audio m-lines offer `rtcp-fb transport-cc` (golden corpus) |
| 1 | A network emulator for tests | M | no (tests only) |
| 2 | `TransportSender` and the send history | M | no: the bytes are the same |
| 3 | Feedback in, loss-based estimate, caps, `OnBandwidthEstimate` | M | new API |
| 4 | `IVideoBitrateControl`; encoders and sources; `VoIPMediaSession` applies it | M | new API; Abstractions version |
| 5 | The delay-based estimate | L | the estimate, when enabled |
| 6 | The pacer | L | video sent from the pacer thread, when enabled |
| 7 | Probing | M | padding packets, when enabled |
| 8 | The circuit breaker | M | see open question 7 |
| 9 | Interop, then defaults; `TWCCBitrateController` obsolete | M | **on by default for `RTCPeerConnection`** |
| 10 | The softphone's `VideoRate` | S | softphone only |
| 11 | RFC 8888 | L | `ack ccfb` offered |
| 12 | Later, if wanted: RTX | L | rtx in offers |

Lines per class touched, now and after (estimates):

| Class | Now | After | Steps | Note |
|---|---|---|---|---|
| `MediaStream` (three files) | 3,332 | ~3,280 | 2, 3, 6 | **Flag.** Already over. Step 2 moves protection and the send out (~110), the share and the pacer hook add ~60. Simulcast's step 1 would take ~450 more out |
| `RTPSession` | 4,245 | ~4,310 | 3, 8 | **Flag.** Already over. Routing, the options and the two events only |
| `RTPChannel`, `TransportWideCC` | 559, 51 | ~570, ~130 | 2, 3 | |
| `VideoStream`, `AudioStream` | 851, 415 | unchanged | | |
| `RtpPacketResendBuffer` | 109 | ~130 | 2 | marks resent entries |
| `TransportSender`, `TransportSendHistory` (new) | — | ~250, ~200 | 2 | |
| `TransportFeedbackAdapter` (new) | — | ~250 | 3 | |
| `CongestionController`, `SendSideBandwidthEstimator`, `LossBasedEstimator` (new) | — | ~300, ~250, ~150 | 3 | |
| `SdpBandwidthLimits` (new) | — | ~150 | 3 | `b=AS`, `b=TIAS`, `b=CT`, `a=maxprate` to bits per second |
| `CongestionControlOptions`, `BandwidthEstimate` (new, public) | — | ~80, ~70 | 3 | |
| `IVideoBitrateControl` (new, Abstractions) | — | ~25 | 4 | |
| VP9, H.264, AV1 encoders; `FFmpegVideoEncoder`; four sources | — | +10 to +30 each | 4 | |
| `Vp8NetVideoEncoderEndPoint` | 236 | ~320 | 4 | the `BaseQIndex` rate rule |
| `VoIPMediaSession` | 485 | ~520 | 4 | |
| `InterArrivalGrouping`, `TrendlineEstimator`, `OveruseDetector`, `AimdRateControl`, `AcknowledgedBitrateEstimator`, `DelayBasedEstimator` (new) | — | ~150, ~180, ~120, ~300, ~120, ~180 | 5 | |
| `RtpPacer`, `PacerThread` (new) | — | ~450, ~150 | 6 | |
| `ProbeController`, `ProbeResultEstimator` (new) | — | ~250, ~150 | 7 | |
| `RtpCircuitBreaker` (new) | — | ~300 | 8 | |
| `TWCCBitrateController` | 259 | ~262 | 9 | `[Obsolete]` |
| `VideoRate`, `NativeSend` | 198, 561 | ~230, ~560 | 10 | |
| `RTCPCcfbFeedback`, `CcfbFeedbackBuilder` (new) | — | ~350, ~250 | 11 | |
| `RTCPCompoundPacket` | 367 | ~390 | 11 | |

No new class is over 450 lines.

**Step 0 – the receive side's loose ends.**
- Audio formats offer `rtcp-fb transport-cc`, as video's do (`DefaultVideoRtcpFeedbackMessages`,
  SDPAudioVideoMediaFormat.cs:131–132). Without it a browser sending to us may not number its
  audio packets, so its own estimate leaves its audio out. Found by reading; the step checks it.
- The 1080p check issue 381 asked for is done, as below.

The check was run on 21 December 2026. Each browser sent a 1920×1080, 30 fps moving pattern to
SIPSorcery for 45 s (`AddMovingVideo` in the test harness), with and without the transport-wide
number agreed. The widths are what the browser sent, from its `outbound-rtp` stats:

| Browser | Feedback | Estimate | Width sent | 1920 wide at |
|---|---|---|---|---|
| Chrome, Edge | agreed | ~3.6 Mbit/s from 0.5 s | 480; 640 at 12 s, 960 at 14 s, 1280 at 26 s | 42 s |
| Chrome, Edge | not agreed | 300 kbit/s for 9 s, then 8% a second | 640; 960 at ~35 s | not in 45 s |
| Chrome, Edge | either, with `x-google-start-bitrate=2500` | 2.5 to 5.4 Mbit/s | 1920 | 0.5 s |
| Firefox | agreed | not reported | 1280 | 20 s |
| Firefox | not agreed | not reported | 1280 | 24 s |

- Chrome and Edge pick their first resolution from their start bitrate, 300 kbit/s, before any
  feedback arrives. Then they step up a size at a time as their encoder's quality allows, and
  hold the encoder to 1.7, 2 or 2.5 Mbit/s for the size it's at, whatever the estimate. So the
  feedback takes the estimate up at once, but not the resolution.
- A busier pattern (smaller tiles, text changing every frame) kept Chrome at 960 wide or less for
  30 s even with feedback.
- `x-google-start-bitrate` is Chrome's own fmtp parameter, not a standard. An application puts it
  on its video format, for example
  `new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000, 1, "x-google-start-bitrate=2500")`,
  and SIPSorcery's answer carries it; no SDP editing is needed. The library doesn't add it by
  itself, because it isn't a standard and the right value depends on the link. It should go with
  the transport-wide number agreed, so the browser can back off if the start was too high.
- `TransportWideCCTests.BrowserSendsFullResolutionAtOnceGivenAStartBitrate` keeps the third row:
  Chrome and Edge send 1920 wide within 5 s given a start bitrate. The 45 s measurements aren't
  a test.

**Step 1 – a network emulator.** `NetworkEmulator` (test/unit or a test helper project).
- A UDP relay with, in each direction:
  - a capacity, a token bucket;
  - a queue with a limit, dropping at the tail;
  - a base delay;
  - random loss;
  - a schedule to change them during a test.
- Two `RTCPeerConnection`s connect through it by having their candidates rewritten to its ports.
- The browser tests use it the same way: the test does the signalling, so it rewrites
  SIPSorcery's candidate to the emulator's port.
- Tests of the emulator itself: rate, delay and loss within tolerance.

**Step 2 – `TransportSender` and the send history** (3.2).
- Tests:
  - the audio and video goldens are unchanged;
  - numbers in the history match those on the wire, across concurrent audio and video threads;
  - a resend is marked and keeps its number;
  - the history's limits hold.

**Step 3 – the first estimate** (3.3, the loss-based part of 3.4, the API of 3.6).
- Tests:
  - feedback matched to the history: wraps, reordering, lost feedback, repeated reports;
  - the loss-based rule against GCC §6;
  - each cap, and TIAS over AS;
  - the event, from a SIP call with receiver reports only and from a WebRTC call over the
    emulator with 5% loss.

**Step 4 – the encoders** (3.6).
- `IVideoBitrateControl`, its implementations, the VP8 rule, and `VoIPMediaSession` applying it.
- A new SIPSorceryMedia.Abstractions version.
- Tests: each encoder's output rate within 20% of a target over 10 s of a test pattern, as
  H264EncodeTests.cs:634 and VP9CodecTests.cs:191 already do for one change, and a source
  forwarding.

**Step 5 – the delay-based estimate** (3.4).
- Tests:
  - each part against hand-worked vectors;
  - the GCC §5.5 state table;
  - over the emulator:
    - a 1 Mbit/s link converges to between 0.8 and 1.0 of it within 10 s;
    - a drop to 500 kbit/s is followed within 2 s;
    - the emulator's queue delay stays under 200 ms after that.
- Without the pacer yet, key frames will show as over-use: step 6 is what fixes that. The
  emulator tests run at a fixed key frame interval to show the before and after.

**Step 6 – the pacer** (3.5).
- Tests:
  - on the manual clock: the pacing rate kept to within one tick's burst;
  - resends first;
  - audio not delayed;
  - a full queue raising the rate;
  - close drops the queue.
- Over the emulator, a key frame's packets spread over its pacing time.
- The send benchmark (risks) before and after.

**Step 7 – probing** (3.4).
- Tests:
  - the clusters' sizes and rates on the manual clock;
  - the probe result from feedback;
  - over the emulator, a 5 Mbit/s link reached within 2 s of the start.
- Browsers: Chrome and Firefox receive padding-only packets on the video SSRC without a decode
  error ([open question 5](#8-open-questions)).

**Step 8 – the circuit breaker** (3.8).
- Tests:
  - each of §4.1, §4.2 and §4.3 on the manual clock, with the CB_INTERVAL formula against
    worked values;
  - the reduce-then-stop sequence;
  - the restart rate limit.

**Step 9 – interop, then defaults** (section 6).
- What interop finds is fixed in PRs of its own.
- Then `Enabled` defaults to true for `RTCPeerConnection` (open question 9), with a release note.
- `TWCCBitrateController` is marked obsolete.

**Step 10 – the softphone** (3.10).

**Step 11 – RFC 8888** (3.9).
- Tests:
  - the packet against RFC 8888's layout;
  - round trips;
  - an answer keeping one format;
  - over the emulator, the same estimate from either format.

**Step 12 – later, if wanted: RTX** (RFC 4588).
- Sending resends and padding on a separate SSRC, with their own numbers.
- That removes the 1.8 item 3 limitation, and probes no longer use the media SSRC.
- It needs rtx in offers and answers, which are left out today (2.2 item 6).

## 6. Testing

What there is:
- `TransportWideCCFeedbackBuilderUnitTest`, `RTCPTWCCFeedbackUnitTest`,
  `RTCPeerConnectionTransportWideCCUnitTest`, `RTPSessionFeedbackRoutingUnitTest`, and the
  audio and video golden tests in test/unit.
- `TransportWideCCTests` in test/browser, which reads the browser's `availableOutgoingBitrate`.
- Nothing for the send side.

- **Unit, per part** (steps 2 to 8): hand-worked vectors and the manual clock, as each step says.
  The GCC draft's constants are checked by name, so a change to one shows in review.
- **Two SIPSorcery ends over the emulator** (steps 3 to 9), the same scenarios each time:
  - a fixed link (1 and 5 Mbit/s);
  - a step down and back up;
  - 5% random loss;
  - a 200 ms base delay;
  - a competing TCP flow (an HTTP download through the emulator) to check the estimate leaves
    it room (RFC 8836 req. 2, 3).
  - Each reports the estimate, the received rate, and the queue delay over time, as CSV in the
    test output. They are slow tests (10 to 30 s each), in their own category.
- **Browsers** (steps 0, 7 and 9, test/browser):
  - Chrome and Firefox receiving from SIPSorcery through the emulator, with the link narrowed
    mid-call. SIPSorcery's estimate follows, the browser keeps decoding (`framesDecoded` rising,
    `freezeCount` low), and its jitter buffer delay stays bounded.
  - Chrome and Edge sending 1080p to SIPSorcery given a start bitrate (step 0, done).
  - Padding-only packets accepted (step 7).
- **By hand** (step 9): the softphone between two networks over a real mobile link, with the
  connection test of src/Softphone/docs/bandwidth-test.md to say what the path carried. Not in CI.

## 7. Risks

- **The send path is hot.** Every packet goes through it. Step 2 adds a lock and a history entry
  per packet, and step 6 a queue. There's no send benchmark (benchmarks/SIPSorcery has ICE and
  SDP ones). The simulcast plan's step 0 adds one; if it hasn't landed, step 2 adds it: VP8
  frames through `VideoStream` to a null channel, before and after steps 2 and 6.
- **Timing.** Delay-based estimation measures delays of a few milliseconds.
  - Our send times are taken in user space, after the lock, so thread pool delays and GC pauses
    on the sending side look like network delay. The pacer thread at above-normal priority, and
    taking the time as close to `BeginSendTo` as possible, are the mitigations.
  - The emulator tests are where it shows.
- **Behaviour changes** when it's turned on:
  - `SendVideo` returning before the packets are sent;
  - the encoders' bitrate changing under the application;
  - streams stopping on the circuit breaker.
  
  Steps 3 to 8 are opt-in so each can be tried before step 9 changes the default.
- **The VP8 port's rate rule** is crude. VP8 users get better results from VP9 or FFmpeg; the
  docs say so.
- **Tuning.** The constants come from the draft and libwebrtc, which were tuned on real networks;
  the emulator isn't one. The softphone test on a mobile link (section 6) is the check.
- **Resends without new numbers** (1.8 item 3) make loss look a little lower than it is, by the
  packets a NACK recovered. RTX (step 12) removes it.
- **Class sizes.** `MediaStream` and `RTPSession` stay over 3,000 lines; the new code is
  in about 20 new classes, none over 450.

## 8. Open questions

1. **The delay filter.** libwebrtc's trendline, what browsers run, or the draft's Kalman filter,
   the only written specification? Suggest the trendline, behind an interface, with the Kalman
   filter tried against the same emulator tests in step 5.
2. **Loss-based.** The draft's §6 rule, or libwebrtc's v2? Suggest §6.
3. **The pacer thread.** One dedicated thread for the process (suggested), or one per transport,
   or the thread pool? And raise the timer resolution on Windows (`timeBeginPeriod`), which
   affects the whole process? Suggest not: budgets make the tick size matter little.
4. **The pacing factor and the queue limit.** libwebrtc's factor wasn't found in the source read
   (2.5 is the commonly quoted value). Suggest 2.5 and 2 s, checked in step 6 over the emulator.
5. **Probing with padding on the media SSRC.** Padding-only packets take RTP sequence numbers on
   the video stream. Browsers should accept them (RFC 3550 §5.1), and step 7 checks. The
   alternative is probing only with media, which is slower, or waiting for RTX. Suggest padding,
   checked.
6. **RTX.** Add it (step 12) so resends and probes get their own SSRC and numbers? Suggest later,
   only if step 9's tests show the resend limitation matters.
7. **The circuit breaker stopping media.** RFC 8834 makes the circuit breaker a MUST for WebRTC.
   Should the library pause a stream by itself, or only raise the event and leave stopping to the
   application? Suggest pausing for `RTCPeerConnection` (the MUST), and the event only for plain
   `RTPSession` and `VoIPMediaSession` unless they opt in.
8. **Resolution and frame rate.** The library gives a bitrate. Should it also scale resolution or
   drop frames when the bitrate is too low for the size, as browsers do? Suggest not: that's the
   source's or application's choice, as the softphone's `VideoRate` makes it. Revisit with
   simulcast. Browsers' own scaling is slow to come back up: Chrome took 42 s to reach 1920 wide
   from a 300 kbit/s start (step 0).
9. **The default.** Off until step 9, then on for `RTCPeerConnection` and off for `RTPSession` and
   `VoIPMediaSession` (SIP)? Suggest yes. SIP calls still get the `b=` caps and the loss-based
   event when enabled.
10. **RFC 8888 or TWCC.** When an offer has both, which does our answer keep? Suggest TWCC while
    browsers send it, and RFC 8888 where a peer only offers that. Revisit when browsers move.
11. **Several video streams.** An equal split (suggested), or a weight per stream the application
    sets? Simulcast will need its own split within a stream either way.
12. **The interface's name and place.** `IVideoBitrateControl` in SIPSorceryMedia.Abstractions,
    implemented by encoders and by sources that own one. It's shared with simulcast's open
    question 8. And an audio one too, for Opus's bitrate? Suggest video only for now.
