// Tests for sdpdiff.js, the SDP diff the softphone's Streams tab and the CLI's SDP inspector page share. Run by
// SdpPageTests.cs with Node, against the copy the CLI embeds.

import { test } from "node:test";
import assert from "node:assert/strict";
import { keyed, lineKey, sdpHtml, sections, wasText } from "./sdpdiff.js";

const OFFER = [
  "v=0", "o=- 1 1 IN IP4 192.0.2.1", "s=-", "c=IN IP4 192.0.2.1", "t=0 0",
  "m=audio 5000 RTP/AVP 0 8", "a=rtpmap:0 PCMU/8000", "a=rtpmap:8 PCMA/8000", "a=sendrecv",
  "m=video 5002 RTP/AVP 96", "a=rtpmap:96 VP8/90000", "a=sendrecv",
].join("\r\n");

const spans = (html) => [...html.matchAll(/<span class="([^"]*)">(.*?)<\/span>/g)].map((m) => ({ cls: m[1], text: m[2] }));

test("with nothing before it, an SDP is just its lines, m= lines marked", () => {
  const out = spans(sdpHtml(OFFER, null));
  assert.equal(out.length, 12);
  assert.deepEqual(out.filter((s) => s.cls === "k").map((s) => s.text), ["m=audio 5000 RTP/AVP 0 8", "m=video 5002 RTP/AVP 96"]);
  assert.ok(out.every((s) => s.cls === "" || s.cls === "k"));
});

test("no SDP is no HTML", () => {
  assert.equal(sdpHtml("", null), "");
  assert.equal(sdpHtml(null, OFFER), "");
});

test("an SDP's lines are escaped", () => {
  const html = sdpHtml("v=0\r\ns=<b>&\"", null);
  assert.ok(html.includes("s=&lt;b&gt;&amp;&quot;"));
  assert.ok(!html.includes("<b>"));
});

test("against the previous SDP: the same, changed, new and gone", () => {
  const hold = OFFER
    .replace("m=audio 5000 RTP/AVP 0 8\r\na=rtpmap:0 PCMU/8000\r\na=rtpmap:8 PCMA/8000\r\na=sendrecv",
      "m=audio 5000 RTP/AVP 0\r\na=rtpmap:0 PCMU/8000\r\na=sendonly\r\na=ptime:20");
  const out = spans(sdpHtml(hold, OFFER));

  assert.equal(out.find((s) => s.text.startsWith("m=audio")).cls, "c k");
  assert.ok(out.find((s) => s.text.startsWith("m=audio")).text.includes("<em>was m=audio 5000 RTP/AVP 0 8</em>"));
  assert.equal(out.find((s) => s.text.startsWith("a=rtpmap:0")).cls, "s");
  assert.equal(out.find((s) => s.text.startsWith("a=sendonly")).text, "a=sendonly<em>was sendrecv</em>");
  assert.equal(out.find((s) => s.text.startsWith("a=ptime")).text, "a=ptime:20<em>new</em>");

  // PCMA is gone, at the end of the audio section, before the video m= line.
  const gone = out.findIndex((s) => s.cls === "del");
  assert.equal(out[gone].text, "a=rtpmap:8 PCMA/8000<em>removed</em>");
  assert.ok(out[gone + 1].text.startsWith("m=video"));

  // The video section hasn't changed.
  assert.ok(out.slice(gone + 1).every((s) => s.cls === "s" || s.cls === "s k"));
});

test("a changed line says only the words that changed, when there are few", () => {
  assert.equal(wasText("m=audio 5000 RTP/AVP 0", "m=audio 6000 RTP/AVP 0"), "5000");
  assert.equal(wasText("a=sendrecv", "a=inactive"), "sendrecv");
  assert.equal(wasText("a=fmtp:96 a=1;b=2", "a=fmtp:96 a=1;b=3 c=4"), "a=fmtp:96 a=1;b=2");
});

test("lines are matched by what they set", () => {
  assert.equal(lineKey("a=sendonly", 1), lineKey("a=inactive", 1));
  assert.notEqual(lineKey("a=sendonly", 1), lineKey("a=sendonly", 2));
  assert.equal(lineKey("a=rtpmap:96 VP8/90000", 1), lineKey("a=rtpmap:96 H264/90000", 1));
  assert.notEqual(lineKey("a=rtpmap:96 VP8/90000", 1), lineKey("a=rtpmap:97 VP8/90000", 1));
  assert.equal(lineKey("o=- 1 1 IN IP4 a", 0), lineKey("o=- 2 2 IN IP4 b", 0));
  assert.notEqual(lineKey("a=candidate:1 1 udp 1 a 1 typ host", 1), lineKey("a=candidate:2 1 udp 1 a 1 typ host", 1));
  assert.deepEqual(keyed(OFFER).map((l) => l.section), [0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2]);
});

test("an SDP splits into its session lines and each m= line's", () => {
  const s = sections(OFFER.replace(/\r\n/g, "\n") + "\n");
  assert.equal(s.session, "v=0\r\no=- 1 1 IN IP4 192.0.2.1\r\ns=-\r\nc=IN IP4 192.0.2.1\r\nt=0 0");
  assert.equal(s.media.length, 2);
  assert.ok(s.media[1].startsWith("m=video 5002"));
  assert.equal(sections("").media.length, 0);

  // One m= line against another's is section 1 against section 1.
  const before = sections(OFFER).media[1];
  const after = sections(OFFER.replace("m=video 5002", "m=video 0")).media[1];
  const out = spans(sdpHtml(after, before));
  assert.equal(out[0].cls, "c k");
  assert.equal(out[0].text, "m=video 0 RTP/AVP 96<em>was 5002</em>");
  assert.ok(out.slice(1).every((x) => x.cls === "s"));
});
