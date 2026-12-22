// Tests for peerreport.js, what sdp lab's peer page says of the browser's side, from what peer.js reads. Run by
// SdpPageTests.cs with Node, against the copy the CLI embeds.

import { test } from "node:test";
import assert from "node:assert/strict";
import { browserName, createFlow, reportOf, rtpmapOf } from "./peerreport.js";

test("a browser is its name and major version", () => {
  const cases = {
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36": "Chrome 143",
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0": "Edge 143",
    "Mozilla/5.0 (X11; Linux x86_64; rv:146.0) Gecko/20100101 Firefox/146.0": "Firefox 146",
    "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.1 Safari/605.1.15": "Safari 26",
    "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) HeadlessChrome/143.0.0.0 Safari/537.36": "Chrome 143",
    "curl/8.1": "a browser",
  };
  for (const [ua, name] of Object.entries(cases)) assert.equal(browserName(ua), name);
  assert.equal(browserName(undefined), "a browser");
});

test("a count is flowing while it goes up, and for a few seconds after", () => {
  const flow = createFlow(3000);
  assert.equal(flow("a", 0, 0), false);
  assert.equal(flow("a", 5, 1000), true);
  assert.equal(flow("a", 5, 2000), true);
  assert.equal(flow("a", 5, 4500), false);
  assert.equal(flow("a", 6, 5000), true);
  assert.equal(flow("b", 0, 5000), false);
  assert.equal(flow("b", 0, 9000), false);
});

test("a codec is written as an rtpmap", () => {
  assert.equal(rtpmapOf({ mimeType: "audio/opus", clockRate: 48000, channels: 2 }), "opus/48000/2");
  assert.equal(rtpmapOf({ mimeType: "audio/PCMU", clockRate: 8000, channels: 1 }), "PCMU/8000");
  assert.equal(rtpmapOf({ mimeType: "video/VP8", clockRate: 90000 }), "VP8/90000");
  assert.equal(rtpmapOf(undefined), undefined);
});

const EMPTY = { browser: "Chrome 143", signalingState: "stable", iceConnectionState: "new", connectionState: "new", negotiationNeeded: true, transceivers: [], stats: [], channels: [] };
const json = (value) => JSON.parse(JSON.stringify(value));

test("a transceiver has its parameters, and its streams from the stats", () => {
  const codec = { id: "C1", type: "codec", payloadType: 96, mimeType: "video/VP8", clockRate: 90000 };
  const report = json(reportOf({
    ...EMPTY,
    transceivers: [{
      index: 2, mid: "1", kind: "video", direction: "sendrecv", currentDirection: "sendonly", hasTrack: true,
      sendParameters: {
        codecs: [{ payloadType: 96, mimeType: "video/VP8", clockRate: 90000 }, { payloadType: 102, mimeType: "video/H264", clockRate: 90000, sdpFmtpLine: "packetization-mode=1" }],
        headerExtensions: [{ uri: "urn:x", id: 3, encrypted: false }], encodings: [{ rid: "h", active: true }, { rid: "l", active: false }],
      },
      receiveParameters: { codecs: [], headerExtensions: [] },
      senderStats: [codec, { id: "O1", type: "outbound-rtp", ssrc: 11, codecId: "C1", rid: "h", packetsSent: 7, bytesSent: 700 },
        { id: "O2", type: "remote-inbound-rtp", ssrc: 11 }],
      receiverStats: [{ id: "I1", type: "inbound-rtp", ssrc: 22, packetsReceived: 0, bytesReceived: 0, packetsLost: 0 }],
    }],
  }, createFlow(), 0));
  const [t] = report.transceivers;
  assert.equal(t.index, 2);
  assert.equal(t.currentDirection, "sendonly");
  assert.deepEqual(t.sendCodecs, [{ payloadType: 96, rtpmap: "VP8/90000" }, { payloadType: 102, rtpmap: "H264/90000", fmtp: "packetization-mode=1" }]);
  assert.deepEqual(t.sendExtensions, [{ uri: "urn:x", id: 3 }]);
  assert.deepEqual(t.encodings, [{ rid: "h", active: true }, { rid: "l", active: false }]);
  assert.deepEqual(t.out, [{ ssrc: 11, payloadType: 96, rtpmap: "VP8/90000", rid: "h", flowing: true, packets: 7, bytes: 700 }]);
  assert.deepEqual(t.in, [{ ssrc: 22, flowing: false, packets: 0, bytes: 0, lost: 0 }]);
});

test("the transport is its selected pair, however the browser marks it", () => {
  const candidates = [
    { id: "L", type: "local-candidate", candidateType: "host", protocol: "udp", port: 5000 },
    { id: "R", type: "remote-candidate", candidateType: "srflx", protocol: "udp", address: "192.0.2.1", port: 6000 },
  ];
  const pair = { id: "P", type: "candidate-pair", localCandidateId: "L", remoteCandidateId: "R", state: "succeeded", nominated: true };
  const local = { type: "host", protocol: "udp", port: 5000 }, remote = { type: "srflx", protocol: "udp", address: "192.0.2.1", port: 6000 };
  const transport = (stats, dtls) => json(reportOf({ ...EMPTY, stats, dtls }, createFlow(), 0)).transport;

  // Chrome has a transport with the pair; Firefox has no transport stats, and marks the pair.
  assert.deepEqual(transport([...candidates, pair, { id: "T", type: "transport", selectedCandidatePairId: "P", dtlsState: "connected", dtlsRole: "client", srtpCipher: "X", iceState: "connected", iceRole: "controlled" }]),
    { dtls: "connected", dtlsRole: "client", srtpCipher: "X", ice: "connected", iceRole: "controlled", local, remote });
  assert.deepEqual(transport([...candidates, { ...pair, selected: true }], "connected"), { dtls: "connected", local, remote });
  assert.deepEqual(transport([...candidates, pair]), { local, remote });
  assert.equal(transport([]), undefined);
});

test("what a browser doesn't give is left out", () => {
  const report = json(reportOf({
    ...EMPTY, channels: [{ label: "a", id: null, state: "connecting", ordered: true }],
    transceivers: [{ index: 0, mid: null, kind: "audio", direction: "sendrecv", currentDirection: null, hasTrack: false }],
  }, createFlow(), 0));
  assert.deepEqual(report.transceivers, [{ index: 0, kind: "audio", direction: "sendrecv", hasTrack: false, out: [], in: [] }]);
  assert.deepEqual(report.channels, [{ label: "a", state: "connecting", ordered: true }]);
  assert.equal("transport" in report, false);
  assert.equal("sctp" in report, false);
});
