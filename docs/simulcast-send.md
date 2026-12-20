# Sending simulcast – plan

How to let an `RTCPeerConnection` publish one video track as several encodings at different
resolutions (simulcast), so that an SFU such as Janus, mediasoup, LiveKit or Cloudflare Realtime
can forward each subscriber the quality that suits it. It was written on 20 December 2026 from
master at `5b77a70cc`, for the "Selective Forwarding Unit (SFU)" entry in
[issue 1226](https://github.com/sipsorcery-org/sipsorcery/issues/1226), which points at
[issue 976](https://github.com/sipsorcery-org/sipsorcery/issues/976). Line numbers are as of
that commit. Where something was found by reading the code and not by running it, it says so.

**Where it's got to** (20 December 2026): planned, nothing started.

## Summary

- **Why.** Issue 976's reporter was a Janus subscriber: a subscriber gets one ordinary stream
  from the SFU whatever the publisher sends, so it needs nothing new. An SFU is a server product
  (rooms, choosing a layer for each subscriber, bandwidth estimation per subscriber, scaling) and
  SIPSorcery shouldn't become one. It should be a good SFU *client*, and the gap there is on the
  publishing side: today a peer connection sends one SSRC per m-line, so an SFU has one quality to
  give every subscriber, and a subscriber on a poor link gets the same stream as one on a good
  link, or nothing.
- **The rule.** As for the [SDP](sdp-negotiation-refactor.md) and [ICE](ice-turn-refactor.md)
  plans: where today's behaviour conflicts with the
  standards, the standard wins. Here there's little existing behaviour to conflict with; the
  standards are RFC 8851 (`a=rid`), RFC 8853 (`a=simulcast`), RFC 8852 (the RtpStreamId SDES item
  and header extension), RFC 9429 (JSEP) and the W3C `addTransceiver` / `RTCRtpSender` API
  ([section 1](#1-the-standards)). Where they leave a choice, [1.6](#16-where-the-standards-leave-a-choice)
  says which way and why.
- **What.**
  1. The W3C API: `addTransceiver(track, { sendEncodings })`, `RTCRtpEncodingParameters` (`rid`,
     `active`, `maxBitrate`, `maxFramerate`, `scaleResolutionDownBy`), and an `RTCRtpSender` with
     `getParameters` / `setParameters`, plus a way to hand it each encoding's frames, which the W3C
     API doesn't need because a browser owns its encoders.
  2. One sender state per encoding (SSRC, sequence numbers, timestamp, the NACK resend buffer,
     sender report statistics, the MID and RID header extensions), in a new internal class
     `RtpEncodingSender`. Today all of that is the stream's, through its one `LocalTrack`
     ([2.2](#22-where-one-ssrc-per-m-line-is-assumed)).
  3. `a=rid` and `a=simulcast` in offers, the `rtp-stream-id` header extension, and RTCP sender
     reports and SDES `RtpStreamId` items for every SSRC.
  4. When the answer doesn't take simulcast, only the first encoding is sent, as browsers do
     ([3.6](#36-when-the-far-end-doesnt-take-simulcast)).
  5. A `SimulcastVideoEncoder` that takes one source's raw frames, scales them, and runs one
     encoder per encoding; a key frame request for one SSRC reaches only that encoding's encoder.
- **What it isn't.** Receiving simulcast ([3.8](#38-receiving-simulcast-out-of-scope) says what an
  SFU builder would need), SVC (`scalabilityMode`), RTX, and dividing a bandwidth estimate among
  the layers, which waits for issue 825 ([section 4](#4-bandwidth-estimation)).
- **Order.** Pin today's sending with golden tests; move the send path out of `MediaStream`;
  sender reports per SSRC; several encodings on a stream; offer/answer; the public API; the VP8
  port at any frame size; the layer encoder; interop against browsers and SFUs. Ten PRs
  ([section 5](#5-steps)). The `MediaStream` class is already 3,060 lines over its two files and
  `RTPSession` and `RTCPeerConnection` are past 3,000, so the new code goes into new classes, and
  step 1 takes about 450 lines out of `MediaStream` before anything is added to it.

## 1. The standards

The clauses below were checked against the RFC text and the W3C Recommendation of 13 March 2025
(section numbers) and its editor's draft (the `setParameters` and "Simulcast functionality"
text), except where marked.

### 1.1 What goes on the wire

An offer for one video track sent as three encodings, full, half and quarter resolution:

```
m=video 9 UDP/TLS/RTP/SAVPF 96
a=mid:0
a=sendonly
a=extmap:1 urn:ietf:params:rtp-hdrext:sdes:mid
a=extmap:2 urn:ietf:params:rtp-hdrext:sdes:rtp-stream-id
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
a=rtcp-fb:96 ccm fir
a=rid:f send
a=rid:h send
a=rid:q send
a=simulcast:send f;h;q
```

An SFU that takes it answers with the directions reversed:

```
a=extmap:2 urn:ietf:params:rtp-hdrext:sdes:rtp-stream-id
a=rid:f recv
a=rid:h recv
a=rid:q recv
a=simulcast:recv f;h;q
```

The publisher then sends three RTP streams on the m-line, each with its own SSRC, sequence
numbers and RTCP sender reports. Each packet carries the MID and the RtpStreamId (`f`, `h` or `q`)
header extensions until the SFU has shown, in a reception report for that SSRC, that it has them.
The SFU sends NACKs, PLIs and FIRs per SSRC; a PLI for `h`'s SSRC asks for a key frame of the
half-resolution encoding only.

### 1.2 SDP: `a=rid` and `a=simulcast`

| Clause | What it says |
|---|---|
| RFC 8851 §4, "SDP 'a=rid' Media Level Attribute" | `a=rid:<rid-id> <direction> [pt=<fmt-list>;]<restriction>=<value>...`, direction "send" or "recv". |
| RFC 8851 §5, "'a=rid' Restrictions" | max-width, max-height, max-fps, max-fs, max-br, max-pps, max-bpp, depend. "All the restrictions are optional and subject to negotiation." |
| RFC 8851 §6.1, "Generating the Initial SDP Offer" | Each rid-id is unique within the media description. |
| RFC 8851 §6.2.1, "'a=rid'-Unaware Answerer" | "the entire 'a=rid' line is ignored." |
| RFC 8851 §6.3, "Generating the SDP Answer" | "The value of the 'direction' field is reversed". |
| RFC 8851 §6.4, "Offerer Processing of the SDP Answer" | A rid in the answer with no matching line in the offer "is ignored". The answer may make restrictions more restrictive than the offer's; the offerer "MAY still apply any restrictions it indicated". It doesn't say in so many words that the offerer must keep to the answer's restrictions. |
| RFC 8851 §10, "Formal Grammar" | `rid-id = 1*(alpha-numeric / "-" / "_")`, no length limit. |
| RFC 8853 §5.1, "Simulcast Attribute" | `a=simulcast:send <streams> recv <streams>`; streams separated by `;`, alternatives for one stream by `,`; a paused stream is "indicated by prepending a '~' to the rid-id". |
| RFC 8853 §5.2, "Simulcast Capability" | "The order of the listed simulcast streams in the 'send' direction suggests a proposed order of preference, in decreasing order." A `~` stream "is paused already from the start of the RTP session" and resumed "as described by the RTP pause/resume specification" (RFC 7728). |
| RFC 8853 §5.3.1, "Generating the Initial SDP Offer" | The offerer "SHALL include one 'a=simulcast' attribute" in the media description. |
| RFC 8853 §5.3.2, "Creating the SDP Answer" | An answerer that supports it "SHALL reverse directionality"; one that doesn't "will remove it in the SDP answer". |
| RFC 8853 §5.3.3, "Offerer Processing the SDP Answer" | No `a=simulcast` in the answer: the offerer "MUST NOT use simulcast towards the answerer". For rid-ids the answer removed: it "MUST NOT send any RTP packets corresponding to the removed rid-ids." |
| RFC 8853 §5.5, "Relating Simulcast Streams" | Implementations "MUST support the RTCP source description (SDES) item method" and "SHOULD support RTP header extension method". |
| RFC 8853 §6.1, "Outgoing from Endpoint with Media Source" | "Each RTP stream (SSRC) is identified by associating it" with an RtpStreamId, sent in RTCP and possibly as a header extension. |
| RFC 8853 §7.1, "Bitrate Adaptation" | Prioritisation "SHOULD be taken from the simulcast stream order on the 'a=simulcast' line". |

### 1.3 RTP and RTCP

| Clause | What it says |
|---|---|
| RFC 8852 §3.1, §3.2 | The RtpStreamId and RepairedRtpStreamId SDES items, types 12 and 13 (IANA, §4.1 and §4.2). RtpStreamId and RepairedRtpStreamId "are constrained to contain only alphanumeric characters". |
| RFC 8852 §3.3, §4.3, §4.4 | The header extensions, `urn:ietf:params:rtp-hdrext:sdes:rtp-stream-id` and `urn:ietf:params:rtp-hdrext:sdes:repaired-rtp-stream-id`. They allow "correlation at stream startup, or after stream changes". |
| RFC 7941 §4.2.3, "Transmission Considerations" | "The general recommendation is to only send header extensions when needed": a sender can stop once feedback (RTCP report blocks, NACKs) shows the item has reached its receivers. |
| RFC 9143 §15 | The MID header extension, which `MediaStream` already sends until a reception report covers the SSRC (MediaStream.cs:1421–1495). |
| RFC 8108 §5, §5.1 | A participant sending several SSRCs "MUST treat each SSRC as a separate participant"; "Each SSRC will maintain its own RTCP-related state information". |
| RFC 8108 §5.3, "Aggregation of Reports into Compound RTCP Packets" | A compound packet may "contain multiple Sender Report (SR) or Receiver Report (RR) packets", provided it begins with an SR or RR. |
| RFC 3550 §6.4.1, §6.6 | A sender report per sending SSRC; a BYE packet can list several SSRCs. |

RepairedRtpStreamId is for RTX (RFC 4588), which SIPSorcery doesn't send: a NACK's packet goes out
again unchanged on its own SSRC (`MediaStream.ResendLostPackets`, MediaStream.cs:1265), and rtx
formats are left out of what we offer and answer (SDPAudioVideoMediaFormat.cs:246–270). So it's
parsed but not offered. An SFU that negotiates NACK without RTX should take retransmissions on
the original SSRC (RFC 4585); step 9 checks each of them does.

### 1.4 JSEP (RFC 9429)

| Clause | What it says |
|---|---|
| §3.7, "Simulcast" | Sending simulcast is supported; "JSEP currently does not provide a mechanism to configure receipt of simulcast." Without negotiation, "the RtpSender will only use the first configured encoding." |
| §5.2.1, "Initial Offers" | With more than one encoding, an `a=rid` line for each, whose "direction MUST be 'send'", a rid generated for any encoding the application didn't name (RFC 8852 §3.3: such ids "SHOULD be 3 bytes or less"), and an `a=simulcast` line with direction "send". An `a=extmap` line for each header extension the application supports. Nothing about pt= or restrictions on the `a=rid` lines; the W3C createOffer steps say "No RID restrictions are set." |
| §5.2.2, "Subsequent Offers" | For an existing transceiver "any 'a=simulcast' line MUST stay the same". |
| §5.8.3, semantics verification | "All rid-ids referenced in an 'a=simulcast' line MUST exist as 'a=rid' lines." |
| §5.10, "Applying a Remote Description" | A header extension the application doesn't support "MUST be ignored". |
| §5.11, "Applying an Answer" | "If simulcast has been negotiated, send the appropriate number of Source RTP Streams." "If the RtpStreamId or RepairedRtpStreamId header extensions have been negotiated and rid-ids have been established, include these header extensions". |

### 1.5 The W3C API

| Section | What it says |
|---|---|
| §5.1 `addTransceiver`, step 8 | Each rid must conform to RFC 8851 §10, else TypeError; "Some but not all encodings contain a rid member", or a rid repeated: TypeError; a `scaleResolutionDownBy` "less than 1.0": RangeError; more encodings than the user agent supports (maxN, "at minimum 1"): "trim sendEncodings from the tail"; for video with no `scaleResolutionDownBy` set, each encoding gets 2^(length − index − 1), so "the last encoding has no scaling applied to it" (4:2:1 for three); a single encoding: "remove any rid member from the lone entry". |
| §5.2 `RTCRtpSender.setParameters` | Rejects with InvalidModificationError if "encodings.length is different", the encodings have "been re-ordered", or a read-only parameter (the rid, the `transactionId`) changed. |
| §5.2.5 `RTCRtpEncodingParameters` | `active` (default true): "Indicates that this encoding is actively being sent"; false sends nothing but keeps the SSRC, so no BYE. `maxBitrate`: "the maximum bitrate that can be used to send this encoding". `maxFramerate`: the same for frame rate, video only. `scaleResolutionDownBy`: "must be greater than or equal to 1.0". `rid` (`RTCRtpCodingParameters`): "can only be set or modified in addTransceiver". |
| §4.4.1.4, "Set the session description" (an answer) | If the answer "is missing all of the previously negotiated layers", remove every encoding "except the first one"; if it's missing some, "remove the dictionaries that correspond to the missing layers". And: "This specification does not allow remotely initiated RID renegotiation." |
| §5.4.1, "Simulcast functionality" | The simulcast envelope (how many encodings, in what order) "is established in the first successful negotiation that involves it sending simulcast"; later negotiations can narrow it "but cannot be reexpanded", and `setParameters` can't change it, only turn encodings off with `active`. Pause and resume (RFC 7728) "is not supported, nor is signaling of pause/resume via SDP Offer/Answer". |

### 1.6 Where the standards leave a choice

1. **The rid grammar.** RFC 8851 §10 allows `-` and `_`; RFC 8852 §3 allows only alphanumerics
   in the RtpStreamId that carries it, and a one-byte header extension element holds 16 bytes
   (RFC 8285 §4.2). The W3C check is RFC 8851's. Suggest the stricter: 1 to 16 alphanumerics,
   else `ArgumentException` ([open question 2](#8-open-questions)).
2. **Order.** The W3C default scaling puts the smallest encoding first, and the fallback to one
   encoding keeps the first, so a peer that doesn't take simulcast gets the quarter-resolution
   stream. RFC 8853 §5.2 reads the order as decreasing preference, and Cloudflare's simulcast
   page lists `f;h;q`, full resolution first. The library keeps the application's order, as W3C
   does, and its documentation says to put full resolution first when non-simulcast peers matter
   ([open question 4](#8-open-questions)).
3. **A paused stream in an answer.** RFC 8853 §5.2 resumes a `~` stream with RFC 7728, which W3C
   doesn't support and SIPSorcery doesn't implement. Suggest: an encoding the answer marks paused
   isn't sent until a later answer lists it without `~`.
4. **An answer that takes `a=simulcast` but not the rtp-stream-id extension.** RFC 8853 §5.5
   makes the SDES method the one that must work, so the encodings are still sent, related by
   their SDES `RtpStreamId` items alone until the first RTCP report arrives
   ([open question 5](#8-open-questions)).

## 2. Where things are now

### 2.1 The code

| Class | Lines | What it has to do with simulcast |
|---|---|---|
| `MediaStream` (MediaStream.cs 2,373 + MediaStream.LossFeedback.cs 687) | 3,060 | The send path: headers, sequence numbers, SRTP, the resend buffer, the MID extension, FEC; receiving key frame requests. One `LocalTrack`, one `RtcpSession` |
| `VideoStream` | 860 | The packetisers (VP8, VP9, AV1, H.264, H.265, MJPEG), all on `LocalTrack`'s timestamp |
| `MediaStreamTrack` | 541 | `Ssrc`, `SeqNum`, `Timestamp`, `HeaderExtensions` |
| `RTCPSession` | 802 | One `Ssrc`; sender statistics and the report timer |
| `RTCPCompoundPacket`, `RTCPSDesReport`, `RTCPBye` | 346, 182, 150 | One SR; SDES with CNAME only; BYE for one SSRC |
| `RTPSession` | 4,245 | RTP and RTCP routing to streams by SSRC; `SendVideo`; `OnKeyFrameRequested` |
| `RTCPeerConnection` | 3,111 | `getTransceivers`; no `addTransceiver` |
| `RTCRtpTransceiver` | 154 | `mid`, `kind`, `setCodecPreferences`, `Stream` |
| `SdesMidExtension`, `RTPHeaderExtension` | 115, 153 | The only SDES header extension; the URI registry |
| `SDP`, `SDPMediaAnnouncement` | 1,614, 1,049 | The parser and the m-line; no `a=rid` or `a=simulcast` |
| `SdpBuilder`, `SdpNegotiator`, `SdpNegotiationResult` | 356, 1,236, 216 | Offers and answers since the SDP refactor |

### 2.2 Where one SSRC per m-line is assumed

1. **The SSRC is the track's.** `MediaStreamTrack.Ssrc` (MediaStreamTrack.cs:88) is made random for
   a local track (326–330), and every header takes it: `CreateSendHeader` (MediaStream.cs:1082).
   Setting `LocalTrack` copies it to the stream's `RtcpSession.Ssrc` (MediaStream.cs:530–534).
2. **Sequence numbers are the track's.** `MediaStreamTrack.GetNextSeqNum` (522) is the one
   counter, read by both `SendRtpRaw` overloads (MediaStream.cs:1011, 1059) and by the ULPFEC
   encoder for its repair packets (1324).
3. **The timestamp is the track's.** Every packetiser in `VideoStream` reads `LocalTrack.Timestamp`
   and `AdvanceTimestamp` moves it on (VideoStream.cs:771–781).
4. **Sender reports.** `RTCPSession` has one `Ssrc` (RTCPSession.cs:94) and one set of sender
   statistics (`PacketsSentCount`, `OctetsSentCount`, `LastRtpTimestampSent`,
   `LastNtpTimestampSent`, 140–160), fed by `RecordRtpPacketSend` (483) from
   `MediaStream.SendRtpBuffer` (MediaStream.cs:1229). `GetRtcpReportLocked` (RTCPSession.cs:663)
   makes one SR, or an RR, plus an SDES with one CNAME chunk; `RTCPCompoundPacket` holds one of
   each (RTCPCompoundPacket.cs:38–40) and `RTCPSDesReport` only the CNAME item
   (RTCPSdesReport.cs:61). The round trip time is measured only from reports on that SSRC
   (RTCPSession.cs:518–528). `RTCPBye` names one SSRC (RTCPBye.cs:46).
5. **The resend buffer.** One per stream (MediaStream.cs:119), keyed by sequence number (1224).
   A NACK reaches it only if `localTrack.Ssrc == feedback.MediaSSRC` (RTPSession.cs:3670–3676).
6. **Key frame requests** (PR #2097). `KeyFrameRequestReceived` (MediaStream.LossFeedback.cs:456)
   takes a PLI only if its media SSRC is `LocalTrack.Ssrc`, and a FIR only for its FCI entry for
   that SSRC. Repeated FIRs are recognised by the last command sequence number per sender SSRC
   (`_lastFirSequenceNumbers`, 79, 482–491); one FIR can carry an entry for each of our SSRCs, each
   with its own sequence number (RFC 5104 §4.3.1), so the key needs the media SSRC too. The
   stream raises `OnKeyFrameRequestedByIndex(index, media)`, which `RTPSession` turns into
   `OnKeyFrameRequested(SDPMediaTypesEnum)` for the first stream of a kind (RTPSession.cs:665–670,
   954): nothing says which encoding.
7. **The MID extension.** Sent until a reception report covers `LocalTrack.Ssrc`, with one
   acknowledged flag and SSRC for the stream (`_isMidAcknowledged`, `_midAcknowledgedSsrc`,
   MediaStream.cs:629–642, 1466–1495).
8. **Header extension values are shared.** The extensions on `LocalTrack.HeaderExtensions` are
   objects that are `Set` and then `Marshal`led for each packet (the loop at MediaStream.cs:1116), so one
   instance can't carry a different rid for each encoding. The MID gets round this by being built
   apart (`GetMidElementToSend`, 1486); the RID has to be built the same way.
9. **RTCP routing.** `RTPSession.GetMediaStream(uint ssrc)` (RTPSession.cs:3934) matches a
   stream's `LocalTrack` or `RemoteTrack` SSRC, so a report or feedback for a second SSRC of ours
   finds no stream.
10. **SDP.** `SdpBuilder` adds one `a=ssrc` for the stream (SdpBuilder.cs:180–183). `a=rid` and
    `a=simulcast` aren't parsed: they go to `ExtraMediaAttributes` (SDPMediaAnnouncement.cs:216),
    as does the rtp-stream-id `a=extmap`, which `RTPHeaderExtension` doesn't know (SDP.cs:709–731).
    None of them goes into our answers.
11. **The API.** There's no `addTransceiver` or `RTCRtpSender`: `IRTCPeerConnection` has them
    commented out (IRTCPeerConnection.cs:498–525). Applications send with `RTPSession.SendVideo`
    (RTPSession.cs:3245), which goes to the first video stream's `VideoStream.SendVideo`
    (VideoStream.cs:601).
12. **FEC.** One `RtpUlpfecEncoder` per stream (MediaStream.cs:163), on the track's sequence
    numbers.

Unchanged by simulcast: the transport-wide-cc and abs-send-time extensions are per track
instance, so every encoding of a track would share one counter, as every packet of the stream
does today (the bandwidth estimation checklist wants one per transport; [section 4](#4-bandwidth-estimation)).

### 2.3 The encoders

- **VP8** (src/Codecs/SIPSorcery.VP8). `VP8Codec` has no rate control: `BaseQIndex` sets the
  quality, `KeyframeIntervalFrames` the GOP. Frame sizes must be multiples of 16
  (VP8Codec.cs:342, frame_encoder.cs:322, 672). That rules out the usual ladders: 640×480 halves
  to 320×240 but quarters to 160×120, and 1280×720 halves to 640×360. The VP8 bitstream itself
  carries any size (RFC 6386 §9.1), so the port can pad to whole macroblocks and write the real
  size (step 6). Found by reading.
- **VP9** (src/Codecs/SIPSorcery.VP9). `TargetBitrateKbps` (VP9Codec.cs:166), and odd sizes are
  handled (295).
- **H.264** (src/Codecs/SIPSorcery.H264). The port refuses simulcast and more than one spatial
  layer: `PortUnsupportedConfiguration` (encoder_ext.cs:3312–3328, the check at 3319, called from
  3229). So one encoder instance per encoding, as for the others. It has `TargetBitrateKbps`
  (H264Codec.cs:162). The port is for education and isn't packaged; for an application, H.264
  means `FFmpegVideoEncoder` (SIPSorceryMedia.FFmpeg), one instance per encoding.
- **AV1** (src/Codecs/SIPSorcery.AV1). `TargetBitrateKbps`.
- **`IVideoEncoder`** (SIPSorceryMedia.Abstractions) has no bitrate member, and adding one breaks
  implementers; the bandwidth estimation checklist already plans an optional interface for it.
- There's no frame scaler: `PixelConverter` (1,254 lines) converts pixel formats only.
- The test sources: `VideoTestPatternSource` is 640×480 (VideoTestPatternSource.cs:36–37);
  `VideoTestCardSource` takes a size (VideoTestCardSource.cs:141).

## 3. The design

### 3.1 The API

```csharp
// W3C §5.2.5 and RTCRtpCodingParameters. Names as the W3C IDL, like the rest of the WebRTC API here.
public class RTCRtpEncodingParameters
{
    public string rid { get; set; }
    public bool active { get; set; } = true;
    public ulong? maxBitrate { get; set; }            // bits per second
    public double? maxFramerate { get; set; }
    public double? scaleResolutionDownBy { get; set; }
}

public class RTCRtpSendParameters                   // W3C §5.2.2
{
    public string transactionId { get; }
    public List<RTCRtpEncodingParameters> encodings { get; }
}

public class RTCRtpTransceiverInit
{
    public RTCRtpTransceiverDirection direction { get; set; } = RTCRtpTransceiverDirection.sendrecv;
    public List<RTCRtpEncodingParameters> sendEncodings { get; set; }
}

public sealed class RTCRtpSender
{
    public MediaStreamTrack track { get; }
    public RTCRtpSendParameters getParameters();
    public Task setParameters(RTCRtpSendParameters parameters);

    // Not W3C: a browser encodes for itself, an application here hands over each encoding's frames.
    public void SendVideo(int encodingIndex, uint durationRtpUnits, ReadOnlySpan<byte> sample);
    public void SendVideoAt(int encodingIndex, uint rtpTimestamp, ReadOnlySpan<byte> sample);
    public event Action<int> OnKeyFrameRequested;     // the encoding a PLI or FIR was for
}

// RTCRtpTransceiver gains: public RTCRtpSender sender { get; }
// RTCPeerConnection gains:
public RTCRtpTransceiver addTransceiver(MediaStreamTrack track, RTCRtpTransceiverInit init = null);
```

- `addTransceiver` makes the checks of W3C §5.1 step 8, as `ArgumentException` for TypeError and
  `ArgumentOutOfRangeException` for RangeError, with the rid rule of 1.6 item 1. maxN is 4 for
  video and 1 for audio ([open question 3](#8-open-questions)); encodings past it are trimmed, as
  W3C says, with a warning in the log. One encoding loses its rid and the transceiver behaves
  exactly as `addTrack` does today.
- `setParameters` takes `active`, `maxBitrate`, `maxFramerate` and `scaleResolutionDownBy`, and
  rejects a change of length, order or rid (`InvalidOperationException` for
  InvalidModificationError). `getParameters` shows the encodings the last answer left (1.5,
  §4.4.1.4).
- `RTPSession.SendVideo` and `SendVideoAt` keep working and send on the first encoding: an
  application that doesn't know about simulcast sends what a non-simulcast peer would get.
  `OnKeyFrameRequested(SDPMediaTypesEnum)` keeps firing for a request on any encoding.
- `IRTCPeerConnection` is left alone: adding members to a public interface breaks implementers.

### 3.2 One sender per encoding

```
 source ──► SimulcastVideoEncoder ──► RTCRtpSender ──► VideoStream ──► RtpEncodingSender × n ──► RTP channel
 raw frames   scale, encode × n        (W3C API)      packetise        SSRC, seq, timestamp,       (bundled)
                 ▲                                                      RID/MID, resend buffer,
                 │ key frame for encoding i                             SR statistics, FEC
                 └──────────── RTCRtpSender ◄── MediaStream ◄── RTPSession: RTCP routed by SSRC
```

`RtpEncodingSender` (internal, src/SIPSorcery/net/RTP/Streams/RtpEncodingSender.cs) owns, for one
encoding: its rid and parameters, SSRC, sequence counter and timestamp, building headers
(`CreateSendHeader`), SRTP protection and the send (`SendRtpRaw`, `SendRtpBuffer`), the resend
buffer and `ResendLostPackets`, the MID and RID elements and when they're acknowledged, its sender
report statistics (3.5), its ULPFEC encoder, and whether it's active and negotiated. `MediaStream`
keeps a list of them. The first is bound to `LocalTrack`: its SSRC, sequence numbers and
timestamp are the track's `Ssrc`, `SeqNum` and `Timestamp`, so code that reads or sets those, and
the protected `SendRtpRaw` overloads subclasses call, behave as today. The others have their own.

All encodings of a stream take the same RTP timestamp for the same frame, from the stream's clock,
so an SFU switching a subscriber between layers sees one timeline; each encoding's sender reports
map it to NTP as usual.

`VideoStream`'s packetisers take the encoding to send on (about 60 lines). The protected and
public `SendRtpRaw` methods of `MediaStream` forward to the first encoding.

### 3.3 Header extensions

A new `RtpStreamIdExtension` (like `SdesMidExtension`) for the rtp-stream-id URI, and the
repaired-rtp-stream-id URI registered so it parses, video only, in
`RTPHeaderExtension.GetRTPHeaderExtensionCore`. An offer has the rtp-stream-id extension when a
transceiver has more than one encoding ([open question 1](#8-open-questions)), at an ID chosen as
the MID's is (SdpBuilder.cs:42–43, 342–353).

Each encoding's packets carry the MID and RID elements until a reception report covers its SSRC,
and again after its SSRC changes: the MID's rule today (RFC 9143 §15), and RFC 7941 §4.2.3's. Both
are built per encoding, not from the shared extension objects (2.2 item 8). With the rid at most
16 bytes, both fit the one-byte form.

### 3.4 SDP

- **Parsing.** `SDPRidAttribute` (rid-id, direction, payload types, restrictions) and
  `SDPSimulcastAttribute` (send and receive lists of alternatives, each with its paused flag) in
  files of their own, parsed by two new cases in `SDP.cs` into `SDPMediaAnnouncement.Rids` and
  `.Simulcast`, and written back by `SDPMediaAnnouncement.ToString`. They leave
  `ExtraMediaAttributes`, where an application may have read them (release note).
- **Offers.** `SdpBuildStream` gets the stream's encodings. With more than one, the m-line has an
  `a=rid:<rid> send` for each and `a=simulcast:send` listing them in the application's order
  (JSEP §5.2.1, RFC 8853 §5.3.1), no restrictions, the rtp-stream-id `a=extmap`, and no `a=ssrc`:
  the SSRCs are new to the SFU either way and each is identified by its RtpStreamId (RFC 8853
  §6.1) ([open question 9](#8-open-questions)). With one encoding, the offer is today's.
- **Applying the answer.** A new `SdpSimulcastNegotiation` (src/SIPSorcery/net/SDP/Negotiation)
  works out from our encodings and the answer's m-line which encodings are sent and which are
  paused (3.6), and puts it in `SdpNegotiationResult`; `RTPSession` applies it to the stream with
  the rest of the result. `SdpNegotiator` rejects an answer whose `a=simulcast` names a rid with
  no `a=rid` line (JSEP §5.8.3), as it rejects other descriptions that break a MUST.
- **The envelope.** Once an answer has taken simulcast, later offers keep the same `a=rid` and
  `a=simulcast` lines (JSEP §5.2.2), less any encoding an answer has dropped, which doesn't come
  back (W3C §5.4.1).
- **Offers from the other side.** An offer with `a=simulcast:send` (a browser publishing to
  SIPSorcery) is answered without `a=rid`, `a=simulcast` or the extension, as a rid-unaware
  answerer does (RFC 8851 §6.2.1, RFC 8853 §5.3.2), so the browser sends one encoding. That's
  what happens today, found by reading (`SdpBuilder` makes the answer's m-lines afresh and
  doesn't copy the offer's unrecognised attributes); a test in step 2 pins it. An offer with `a=simulcast:recv` (an SFU that makes
  the offer and asks for simulcast) is the W3C "proposed send encodings" case
  (§4.4.1.4); none of the four SFUs needs it, so it's step 10, if one does.

### 3.5 RTCP

- **Sender statistics per SSRC.** `RTCPSession`'s sender half (the counts, the last RTP and NTP
  timestamps, `GetSenderReportRtpTimestamp`, the round trip time from LSR and DLSR) moves into a
  new `RtcpSenderStatistics`, one per encoding.
- **One compound packet.** The stream's report has an SR for each encoding that has sent since
  the last report (RFC 8108 §5.3), the reception report blocks in the first, and one SDES with a
  chunk per SSRC: CNAME, and RtpStreamId for an encoding with a rid (RFC 8852 §3.1, the MUST of
  RFC 8853 §5.5). An encoding that isn't active sends no SR, and no BYE (W3C §5.2.5).
- **The round trip time** comes from a reception report for any of the stream's SSRCs, so it
  doesn't go stale when an SFU stops wanting the first encoding.
- **BYE** names every encoding's SSRC (RFC 3550 §6.6).
- **Routing.** `GetMediaStream(uint ssrc)` matches any encoding's SSRC; a NACK goes to its
  encoding's resend buffer; a PLI or a FIR entry to its encoding, which raises
  `RTCRtpSender.OnKeyFrameRequested(index)`. FIR repeats are recognised per sender and media SSRC.
  About 25 lines in `RTPSession.OnReceiveRTCPPacket` (3624–3700) and `GetMediaStream`.

### 3.6 When the far end doesn't take simulcast

| The answer | What we send |
|---|---|
| No `a=simulcast` | The first encoding only, with its own SSRC, as a plain stream: no RID element. The other encodings are removed (W3C §4.4.1.4; RFC 8853 §5.3.3; JSEP §3.7), and `getParameters` shows one. |
| `a=simulcast:recv` with some of our rids | Those encodings; the others are removed for good (W3C §4.4.1.4, §5.4.1). |
| A rid marked `~` | Not sent until a later answer lists it without `~` (1.6 item 3). |
| An `a=rid` we didn't offer | Ignored (RFC 8851 §6.4). |
| `a=rid` restrictions (max-width and the rest) | Kept with the encoding and given to `SimulcastVideoEncoder`, which keeps within them. RFC 8851 §6.4 doesn't quite require it, but an answer that narrows a stream wants it narrower. Whether any of the SFUs sends restrictions, step 9 shows. |
| `a=simulcast` naming a rid with no `a=rid` | The answer is rejected (JSEP §5.8.3). |
| Simulcast taken, the extension not | Every encoding, with SDES only (1.6 item 4). |

That an application can send through the first encoding without knowing which case it got is
what makes the fallback safe: `RTPSession.SendVideo` always reaches the encoding that's sent.

### 3.7 Encoding the layers

- **`I420Scaler`** (SIPSorceryMedia.Abstractions, new file, about 250 lines): a box filter for
  halving and quartering, bilinear for other factors, even output sizes. In Abstractions so the
  codec packages and sources can use it too.
- **`SimulcastVideoEncoder`** (src/SIPSorcery/app/Media, about 350 lines). Made with an
  `RTCRtpSender` and a factory, `Func<int, RTCRtpEncodingParameters, IVideoEncoder>`, called once
  per encoding. It takes raw frames, subscribed to an `IVideoSource`'s raw sample events as
  `Vp8NetVideoEncoderEndPoint` is today, converts each frame to I420 once, and for each encoding
  that is active and due (`maxFramerate` drops frames): scales by `scaleResolutionDownBy`, encodes
  with that encoding's encoder, and calls `sender.SendVideo(index, ...)`. The encodings run one
  after another on the source's thread: three layers at 1, ¼ and 1⁄16 of the pixels cost about
  1.3 times the full-size encode.
- **Key frames.** `sender.OnKeyFrameRequested(index)` forces a key frame on that encoding's
  encoder only. An encoding turned active again starts with a key frame, which the SFU needs to
  switch a subscriber to it.
- **`active: false`** skips the encoder as well as the sending, so a paused layer costs nothing.
- **`maxBitrate`** goes to the encoder's target bitrate through the optional bitrate interface
  the bandwidth estimation work plans (2.3; [open question 8](#8-open-questions)): VP9, H.264,
  AV1 and FFmpeg have one. The VP8 port has no rate control, so for VP8 the factory picks each
  layer's `BaseQIndex`, and `maxBitrate` is documented as not enforced.
- **Codecs.** VP8 after step 6, VP9 now, H.264 through FFmpeg (or the port, for learning), AV1:
  one instance per encoding for all of them, so the H.264 port's missing simulcast mode doesn't
  matter.

The VP8 packetiser sends a one-byte payload descriptor with no PictureID (VideoStream.cs:387–388).
SFUs that switch a subscriber between VP8 layers rewrite PictureID and TL0PICIDX when they're
there; whether any of them needs them is for step 9 to find out ([open question 7](#8-open-questions)).

### 3.8 Receiving simulcast (out of scope)

What an SFU built on SIPSorcery would need, none of it in this plan:

- Answering `a=simulcast:send` with `recv` (RFC 8853 §5.3.2), and several remote SSRCs on one
  m-line, told apart by the RID header extension and the SDES item. Today a new remote SSRC
  *replaces* the remote track's (MediaStream.cs:1684–1692, 1836–1847), so three layers would take
  turns at being the stream.
- Per remote SSRC: the reorder buffer, the NACK requester, key frame requests, reception reports
  (`RTCPSession` keeps one reception report today).
- RTX and RepairedRtpStreamId, which browsers use for their retransmissions.
- Then the SFU proper, which is an application: forwarding, choosing a layer per subscriber,
  rewriting sequence numbers, timestamps and VP8 picture IDs on a switch, asking for a key frame
  on a switch, bandwidth estimation per subscriber, rooms.

## 4. Bandwidth estimation

Issue 1226's checklist for issue 825 (bandwidth estimation) has none of its items done. Simulcast
doesn't need it to be useful, because the SFU does the per-subscriber part: it sends each
subscriber the layer that subscriber's link can take.

**Works without it:**

- A static ladder: each encoding's `maxBitrate` sets its encoder's target (3.7), and the
  application picks a ladder its uplink can carry. The publisher's total is the sum.
- The SFU turning layers off: LiveKit tells its clients which qualities have subscribers over its
  own signalling; an application can call `setParameters` with `active: false` for the rest, and
  the encoder and the sending stop. Janus and Cloudflare forward what subscribers ask for; their
  documentation has no way of asking a publisher to stop a layer, so for them all layers are sent.
- Key frames: each layer's own, on request (3.7).

**Waits for it** (the checklist items in brackets):

- Dividing an estimate among the layers in the `a=simulcast` order of preference (RFC 8853 §7.1),
  and turning off the layers that don't fit when the uplink narrows (the send-side estimate; the
  encoder bitrate interface). Until then a narrowing uplink loses packets from every layer.
- REMB from the SFU (Janus sends it) and the remote `b=TIAS`/`b=AS` capping the total (the
  estimate's caps).
- Pacing (its own item): with three layers, a start or a PLI to every SSRC sends three key frames
  at once.
- One transport-wide sequence counter (the first item): simulcast neither needs nor breaks it;
  the encodings of a stream share its counter.

## 5. Steps

Each step is one PR. Only the ones marked change behaviour; until step 5 nothing reaches the wire
any differently.

| Step | What | Size | Behaviour change |
|---|---|---|---|
| 0 | Golden tests for today's sending | S | no |
| 1 | `RtpEncodingSender`: the send path out of `MediaStream` | M | no |
| 2 | `a=rid`, `a=simulcast`, the rtp-stream-id extension: parse and write | M | the attributes leave `ExtraMediaAttributes` |
| 3 | Sender reports per SSRC | M | no (one encoding) |
| 4 | Several encodings on a stream | L | no (internal) |
| 5 | Offer and answer | M | only with encodings set |
| 6 | VP8 port: any even frame size | S | sizes that threw now encode |
| 7 | The public API: `addTransceiver`, `RTCRtpSender` | M | new API |
| 8 | `I420Scaler`, the bitrate interface, `SimulcastVideoEncoder` | M | new API |
| 9 | Interop: browsers, Cloudflare, Janus | M | fixes it finds, in PRs of their own |
| 10 | Later, if needed: answering an offer that asks for simulcast | M | — |

Lines per class touched, now and after (estimates):

| Class | Now | After | Steps | Note |
|---|---|---|---|---|
| `MediaStream` (both files) | 3,060 | 2,620 after step 1, about 2,720 after step 4 | 1, 3, 4 | **Flag.** Stays in the 2.5–3k band. Step 1 takes ~450 out; its receive-side repair (ULPFEC receive, the NACK requester, ~1,000 lines) could follow as a refactor of its own ([open question 10](#8-open-questions)) |
| `RtpEncodingSender` (new) | — | ~550, then ~650 | 1, 4 | |
| `VideoStream` | 860 | ~920 | 4 | |
| `RTCPSession` | 802 | ~720 | 3 | |
| `RtcpSenderStatistics` (new) | — | ~200 | 3 | |
| `RTCPCompoundPacket`, `RTCPSDesReport`, `RTCPBye` | 346, 182, 150 | ~400, ~260, ~190 | 3 | |
| `RTPSession` | 4,245 | ~4,290 | 4, 5 | **Flag.** Already over. Only routing and applying the result go in (~45 lines); everything else is in the new classes |
| `RTCPeerConnection` | 3,111 | ~3,170 | 7 | **Flag.** Already over. `addTransceiver` and forwarding only (~60); the checks and the sender are in `RTCRtpSender` |
| `RTCRtpTransceiver` | 154 | ~190 | 7 | |
| `RTCRtpSender`, `RTCRtpEncodingParameters` (new) | — | ~300, ~150 | 7 | |
| `SDP`, `SDPMediaAnnouncement` | 1,614, 1,049 | ~1,650, ~1,090 | 2 | |
| `SDPRidAttribute`, `SDPSimulcastAttribute`, `RtpStreamIdExtension` (new) | — | ~180, ~200, ~110 | 2 | |
| `SdpBuilder`, `SdpBuildInput` | 356, 236 | ~420, ~260 | 5 | |
| `SdpNegotiator`, `SdpNegotiationResult` | 1,236, 216 | ~1,270, ~240 | 5 | |
| `SdpSimulcastNegotiation` (new) | — | ~280 | 5 | |
| `VP8Codec`, VP8 `frame_encoder` | 598, 1,218 | ~620, ~1,280 | 6 | |
| `I420Scaler`, `SimulcastVideoEncoder` (new) | — | ~250, ~350 | 8 | |

**Step 0 – pin today's sending.** Golden tests for one video stream, as
`VideoStreamPacketisationGoldenUnitTest` does for packetisation: the packets with their header
extensions (MID until a reception report, then not), the RTCP compound packet (SR, SDES, BYE),
a NACK's resend, and PLI and FIR reaching `OnKeyFrameRequested`. Steps 1, 3 and 4 run them
unchanged. And the send benchmark of section 7.

**Step 1 – `RtpEncodingSender`.** Moves MediaStream.cs:1004–1373 and 1421–1500 (the send path,
resend, FEC send, the MID state) into the new class, one instance bound to `LocalTrack`;
`MediaStream` forwards its protected and public `SendRtpRaw` overloads and `ResendLostPackets`.
No behaviour change; step 0's goldens prove it.

**Step 2 – the SDP attributes and the extension.** `SDPRidAttribute`, `SDPSimulcastAttribute`,
`RtpStreamIdExtension` and the repaired-rtp-stream-id URI; parsing and writing. Tests: the
grammars (RFC 8851 §10, RFC 8853 §5.1), round trips, the examples in RFC 8853 §5.6, and a
browser-style simulcast offer answered as today, without them.

**Step 3 – sender reports per SSRC.** `RtcpSenderStatistics` out of `RTCPSession`; several SRs
in a compound packet; SDES chunks with the RtpStreamId item; BYE with a list. With one encoding
the bytes are step 0's.

**Step 4 – several encodings on a stream.** `MediaStream`'s list of encoding senders, each with
its own SSRC, sequence numbers and FEC encoder; the RID element; the packetisers on an encoding;
the RTCP routing in `RTPSession` (3.5); key frame requests per encoding. Set from tests through an
internal method. Tests: a raw UDP socket standing in for the SFU sees three SSRCs, each with
contiguous sequence numbers and its RID until a reception report for it; a NACK for one SSRC
resends from its buffer; a PLI for one reaches only its index.

**Step 5 – offer and answer.** The offer lines (3.4), `SdpSimulcastNegotiation` and the cases of
3.6, the envelope in later offers, the JSEP §5.8.3 check. Tests for each row of 3.6, and that an
offer with one encoding is unchanged (the SDP golden corpus).

**Step 6 – the VP8 port at any even size.** Pad the source to whole macroblocks by repeating its
edge, encode, and write the real width and height in the key frame header. Tests: 160×120,
640×360 and 1278×718 frames decode, with the port's decoder and with FFmpeg's, at their own size
and close to the source.

**Step 7 – the public API.** 3.1. `RTCRtpTransceiverDirection` if there isn't one by then. Tests:
the W3C step 8 checks, the default scaling, `setParameters`' refusals, `active: false` stopping a
layer's packets and SRs.

**Step 8 – the layer encoder.** `I420Scaler`, the optional bitrate interface (with issue 825's
work, if it hasn't landed: [open question 8](#8-open-questions)) on the encoders that have
`TargetBitrateKbps`, and `SimulcastVideoEncoder`. A new SIPSorceryMedia.Abstractions version.
Tests: scaler output against a known pattern, sizes, `maxFramerate`, a key frame request for one
index forcing only that encoder.

**Step 9 – interop.** Section 6. What it finds (the PictureID, `a=ssrc`, the order of rids
an SFU expects) is fixed in PRs of its own.

**Step 10 – later, if an SFU needs it.** An offer with `a=simulcast:recv` makes the encodings for
the transceiver it's answered on (W3C §4.4.1.4's proposed send encodings).

## 6. Testing

What there is: `VideoStreamPacketisationGoldenUnitTest`, `RTPSessionFeedbackRoutingUnitTest`,
`RTPSessionNackRetransmissionUnitTest`, `RTPSessionLossFeedbackUnitTest`,
`RTPSessionRtcpLifecycleUnitTest` and `RTCPeerConnectionHeaderExtensionUnitTest` in test/unit;
the SDP golden corpus in test/unit/net/SDP/Golden; the browser harness in test/browser; the
CloudflareSfu example. Nothing about simulcast.

- **Unit, SDP** (steps 2 and 5): the attribute grammars and round trips; the offer for one and for
  three encodings, checked by line; every row of 3.6; the envelope over a re-offer and after an
  answer drops a rid; the corpus unchanged.
- **Unit, RTP and RTCP** (steps 0, 3, 4): as each step says. A raw socket in place of the SFU keeps
  them to plain RTP, as the NACK tests are now.
- **Unit, API and encoder** (steps 7 and 8): as each step says.
- **Browsers** (step 9, test/browser/SimulcastTests.cs). No browser receives simulcast on one
  m-line (JSEP §3.7), which gives two tests:
  1. *As the browser answers.* SIPSorcery offers three encodings; whatever the browser answers,
     SIPSorcery must send what it took: if it drops `a=simulcast`, the browser's `getStats` shows
     one inbound video stream, the first encoding's size.
  2. *One m-line per rid.* The test is the signalling ([README](../test/browser/README.md)), so it
     rewrites SIPSorcery's offer for the browser into three m-lines, one per rid, giving the
     rtp-stream-id extension's ID to the MID URI, so the browser files each layer under its own
     m-line; and rewrites the browser's answer back into one m-line with `a=simulcast:recv`. The
     browser then decodes all three: `getStats` shows three inbound streams at full, half and
     quarter size, and `setParameters` with `active: false` on one stops its packets. This needs
     real VP8 frames (the harness sends placeholder payloads today): `SimulcastVideoEncoder` with
     the VP8 port and `VideoTestCardSource`. The SDP rewriting goes in `SdpView` or a helper next
     to it, about 150 lines.
- **Cloudflare Realtime, by hand** (step 9). The CloudflareSfu example gets a simulcast option:
  `VideoTestCardSource` at 1280×720 into `SimulcastVideoEncoder` with three VP8 encoders, `f`, `h`
  and `q`, full resolution first, as Cloudflare's simulcast page does. The page gets buttons that
  ask for a layer through the proxy with `PUT .../tracks/update` and `simulcast.preferredRid`; the
  Kiota client already has the models (RealtimeSfu/Models/TrackObject_simulcast.cs). Needs
  `CLOUDFLARE_APPID` and `CLOUDFLARE_API_TOKEN`, so not in CI.
- **Janus, by hand** (step 9). The VideoRoom plugin in Docker: publish with simulcast over its
  HTTP API, subscribe with the Janus demo page and switch substreams. Written up in the example's
  README; a CI job is possible later.
- **LiveKit and mediasoup** aren't SDP-only: LiveKit's publisher tells the server its layers over
  LiveKit's own signalling, and mediasoup takes RTP parameters (encodings by rid or SSRC), not SDP.
  An application can make both from what SIPSorcery negotiates; the library doesn't, and they
  aren't tested here.

## 7. Risks

- **The send path is hot.** Every packet goes through it; the move in step 1 mustn't add an
  allocation or a lock per packet. The goldens pin the bytes, not the cost, and there's no
  benchmark for sending (benchmarks/SIPSorcery has ICE and SDP ones): step 0 adds one, sending
  VP8 frames through `VideoStream` to a null channel, to compare before and after steps 1 and 4.
- **SFU expectations the standards don't cover**: rid names, the order of rids, the VP8
  PictureID, `a=ssrc` lines. Step 9 is where they show; the design keeps each a small change.
- **The first encoding is special.** It's the track's SSRC, the fallback, and what
  `RTPSession.SendVideo` sends. An application that lists the quarter-resolution layer first, as
  the W3C default does, sends that to every peer that doesn't take simulcast (1.6 item 2).
- **CPU.** Three encodes per frame in managed code. The VP8 and H.264 ports are slow at high
  resolutions; a 720p ladder with the VP8 port may not keep up at 30 fps. Measure in step 8.
- **Class sizes.** `MediaStream` stays near 2,700 lines, and `RTPSession` and `RTCPeerConnection`
  grow a little (section 5).

## 8. Open questions

1. **Offer the rtp-stream-id extension only with more than one encoding?** Chrome offers it on
   every video m-line. Offering it always changes every video offer (and the golden corpus) for
   nothing. Suggest only with simulcast.
2. **The rid rule.** Alphanumerics, 1 to 16 (RFC 8852 §3 and the one-byte extension), stricter
   than W3C's RFC 8851 grammar? Suggest yes.
3. **maxN.** How many encodings to allow before trimming? Suggest 4 for video, 1 for audio.
4. **The fallback's resolution.** W3C keeps the first encoding as it is, even scaled down by 4.
   Follow it and document "full resolution first"? Or reset the survivor's
   `scaleResolutionDownBy` to 1? Suggest follow W3C.
5. **Simulcast without the extension.** Send all encodings, related by SDES only (RFC 8853 §5.5),
   or treat it as no simulcast? Suggest the standard, with a warning in the log.
6. **Paused streams.** Treat `~` in an answer as not sent until a later answer, with no RFC 7728?
   Suggest yes.
7. **VP8 PictureID.** Add the 15-bit PictureID (RFC 7741 §4.2) to every VP8 packet now, as
   libwebrtc sends it, or only if an SFU needs it? It changes the bytes of every VP8 packet.
   Suggest wait for step 9.
8. **The encoder bitrate interface.** Shared with issue 825's checklist. Its name and package
   (SIPSorceryMedia.Abstractions), and whether step 8 adds it or waits for that work. Suggest step
   8 adds it, as the checklist describes it.
9. **`a=ssrc` with simulcast.** Leave the encodings' SSRCs out of the offer? Suggest yes, checked
   against Janus and Cloudflare in step 9.
10. **`MediaStream`'s size.** About 2,700 lines after this plan. Move its receive-side repair out
    as a refactor of its own, later? Suggest yes, after step 4.
