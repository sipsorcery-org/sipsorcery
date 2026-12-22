// What a browser says of a session: the report sdp lab's peer page (peer.js) sends once a second, flattened from its
// transceivers, getParameters() and getStats(). It's the browser property of the trace's peer events, and model.js
// reads it. No DOM and no peer connection here, only what was read from one, so Node can test it.
//
// { browser, signalingState, iceConnectionState, connectionState, negotiationNeeded,
//   transceivers: [{ index, mid, kind, direction, currentDirection, hasTrack,
//     sendCodecs, receiveCodecs: [{ payloadType, rtpmap, fmtp }], sendExtensions, receiveExtensions: [{ uri, id }],
//     encodings: [{ rid, active }], out, in: [{ ssrc, payloadType, rtpmap, rid, flowing, packets, bytes, lost }] }],
//   transport: { dtls, dtlsRole, srtpCipher, ice, iceRole, local, remote: { type, protocol, address, port } },
//   sctp: { state, maxMessageSize }, channels: [{ label, id, state, ordered }] }
//
// What a browser doesn't give is left out. The counts (packets, bytes, lost) change all the time: the lab leaves them
// out when it looks for news (SdpBrowserLab.cs has their names too), which is what flowing is for.

// "Chrome 143" from a user agent string: the name and major version, which is all that says anything.
export function browserName(userAgent) {
  const ua = String(userAgent ?? "");
  for (const [name, pattern] of [["Edge", /\bEdg(?:e|A|iOS)?\/(\d+)/], ["Firefox", /\b(?:Firefox|FxiOS)\/(\d+)/],
    ["Chrome", /\b(?:HeadlessChrome|Chrome|CriOS)\/(\d+)/], ["Safari", /\bVersion\/(\d+)[\d.]* (?:Mobile\/\S+ )?Safari\//]]) {
    const m = pattern.exec(ua);
    if (m) return `${name} ${m[1]}`;
  }
  return "a browser";
}

// Whether a count is going up: true until it's been the same for windowMs. One made for a page, called with a key for
// each count.
export function createFlow(windowMs = 3000) {
  const seen = new Map();
  return (key, count, now) => {
    const last = seen.get(key);
    if (!last || last.count !== count) {
      seen.set(key, { count, at: now, moved: !!last || count > 0 });
      return count > 0;
    }
    return last.moved && count > 0 && now - last.at < windowMs;
  };
}

// A codec as an a=rtpmap has it, from a codec of getParameters() or getStats(): "opus/48000/2".
export function rtpmapOf(codec) {
  if (!codec?.mimeType) return undefined;
  const name = codec.mimeType.slice(codec.mimeType.indexOf("/") + 1);
  return `${name}/${codec.clockRate}${codec.channels > 1 ? `/${codec.channels}` : ""}`;
}

const codecsOf = (parameters) => parameters?.codecs?.map((c) => ({ payloadType: c.payloadType, rtpmap: rtpmapOf(c), fmtp: c.sdpFmtpLine || undefined }));
const extensionsOf = (parameters) => parameters?.headerExtensions?.map((e) => ({ uri: e.uri, id: e.id }));

// The RTP streams of a sender's or receiver's stats: type is outbound-rtp or inbound-rtp.
function rtpOf(stats, type, flow, now) {
  const byId = new Map((stats ?? []).map((s) => [s.id, s]));
  return (stats ?? []).filter((s) => s.type === type && s.ssrc != null).map((s) => {
    const codec = byId.get(s.codecId);
    const packets = (type === "inbound-rtp" ? s.packetsReceived : s.packetsSent) ?? 0;
    return {
      ssrc: s.ssrc, payloadType: codec?.payloadType, rtpmap: rtpmapOf(codec), rid: s.rid || undefined,
      flowing: flow(`${type}:${s.ssrc}`, packets, now), packets,
      bytes: (type === "inbound-rtp" ? s.bytesReceived : s.bytesSent) ?? 0,
      lost: type === "inbound-rtp" ? s.packetsLost : undefined,
    };
  });
}

const candidateOf = (c) => (c ? { type: c.candidateType, protocol: c.protocol, address: c.address || c.ip || undefined, port: c.port } : undefined);

// The transport's states and the candidate pair it uses. dtls is a sender's transport's state, for a browser with no
// transport stats.
function transportOf(stats, dtls) {
  const byId = new Map((stats ?? []).map((s) => [s.id, s]));
  const t = (stats ?? []).find((s) => s.type === "transport" && s.selectedCandidatePairId) ?? (stats ?? []).find((s) => s.type === "transport");
  const pairs = (stats ?? []).filter((s) => s.type === "candidate-pair");
  const pair = byId.get(t?.selectedCandidatePairId) ?? pairs.find((s) => s.selected) ?? pairs.find((s) => s.nominated && s.state === "succeeded");
  if (!t && !pair && !dtls) return undefined;
  return {
    dtls: t?.dtlsState ?? dtls, dtlsRole: t?.dtlsRole, srtpCipher: t?.srtpCipher, ice: t?.iceState, iceRole: t?.iceRole,
    local: candidateOf(byId.get(pair?.localCandidateId)), remote: candidateOf(byId.get(pair?.remoteCandidateId)),
  };
}

// The report, from what peer.js read: the peer connection's states, its transceivers, each with its parameters and its
// sender's and receiver's stats, and the connection's own stats, all as plain arrays.
export function reportOf(read, flow, now) {
  return {
    browser: read.browser, signalingState: read.signalingState, iceConnectionState: read.iceConnectionState,
    connectionState: read.connectionState, negotiationNeeded: read.negotiationNeeded,
    transceivers: read.transceivers.map((t) => ({
      index: t.index, mid: t.mid ?? undefined, kind: t.kind, direction: t.direction, currentDirection: t.currentDirection ?? undefined, hasTrack: t.hasTrack,
      sendCodecs: codecsOf(t.sendParameters), receiveCodecs: codecsOf(t.receiveParameters),
      sendExtensions: extensionsOf(t.sendParameters), receiveExtensions: extensionsOf(t.receiveParameters),
      encodings: t.sendParameters?.encodings?.map((e) => ({ rid: e.rid, active: e.active })),
      out: rtpOf(t.senderStats, "outbound-rtp", flow, now), in: rtpOf(t.receiverStats, "inbound-rtp", flow, now),
    })),
    transport: transportOf(read.stats, read.dtls),
    sctp: read.sctp ?? undefined,
    channels: read.channels.map((c) => ({ label: c.label, id: c.id ?? undefined, state: c.state, ordered: c.ordered })),
  };
}
