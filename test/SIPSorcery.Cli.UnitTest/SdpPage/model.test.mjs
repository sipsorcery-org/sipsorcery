// Tests for model.js, the SDP inspector page's model of a trace. Run by SdpPageTests.cs with Node, against the
// copy the CLI embeds, with traces it has just written with "sdp explain": asterisk.jsonl (an offer, a hold and a
// resume), weoffer.jsonl (our offer, Chrome's answer), safari.jsonl (Safari's offer with a data channel), and
// nocodec.jsonl (an offer with no codec in common).

import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import {
  buildModel, cellOf, DATA_KEY, decisionOf, exchangesOf, exchangeTitle, extmapsOf, glyphOf, mLineOf, parseTrace, peerStreamOf, sdpPair, snapshotBefore, transceiverOf,
} from "./model.js";
import { sdpHtml, sections } from "./sdpdiff.js";

const load = (name) => {
  const trace = parseTrace(readFileSync(new URL(`./${name}`, import.meta.url), "utf8"));
  assert.equal(trace.error, undefined, trace.error);
  return buildModel(trace);
};
const row = (model, key) => model.streams.find((r) => r.key === key);
const cells = (model, key) => model.exchanges.map((x) => cellOf(row(model, key), x, snapshotBefore(model, x)));

const HEADER = JSON.stringify({ event: "header", format: "sipsorcery-sdp-trace", version: 1, at: "2026-12-21T09:30:00Z", redacted: true });

// ---- Reading ----

test("a trace that isn't one says why", () => {
  assert.match(parseTrace("").error, /empty/);
  assert.match(parseTrace("\n\n").error, /empty/);
  assert.match(parseTrace("v=0").error, /Line 1 isn't JSON/);
  assert.match(parseTrace("{}").error, /Line 1 has no event/);
  assert.match(parseTrace(JSON.stringify({ event: "note", text: "x" })).error, /header/);
  assert.match(parseTrace(JSON.stringify({ event: "header", format: "other", version: 1 })).error, /header/);
  assert.match(parseTrace(JSON.stringify({ event: "header", format: "sipsorcery-sdp-trace", version: 2 })).error, /version 2/);
  assert.match(parseTrace(`${HEADER}\n\n{nope`).error, /Line 3/);
});

test("a trace's lines can end either way, and blank ones are skipped", () => {
  const trace = parseTrace(`${HEADER}\r\n\r\n${JSON.stringify({ event: "note", text: "x" })}\r\n`);
  assert.equal(trace.error, undefined);
  assert.equal(trace.events.length, 1);
  assert.equal(trace.header.redacted, true);
});

// ---- Cells ----

test("each direction pair has its glyph", () => {
  const cases = [
    ["SendRecv", "SendRecv", "⇄"], ["SendRecv", "RecvOnly", "→"], ["SendOnly", "SendRecv", "→"], ["SendOnly", "RecvOnly", "→"],
    ["RecvOnly", "SendOnly", "←"], ["SendRecv", "SendOnly", "←"], ["RecvOnly", "SendRecv", "←"],
    ["SendRecv", "Inactive", "◦"], ["Inactive", "SendRecv", "◦"], ["SendOnly", "SendOnly", "◦"], ["RecvOnly", "RecvOnly", "◦"],
  ];
  for (const [local, remote, glyph] of cases) assert.equal(glyphOf(local, remote), glyph, `${local} ${remote}`);
});

test("a hold and a resume: three exchanges, the audio both ways, ours only, both ways", () => {
  const model = load("asterisk.jsonl");
  assert.equal(model.exchanges.length, 3);
  assert.deepEqual(model.exchanges.map((x) => x.by), ["them", "them", "them"]);
  assert.deepEqual(model.exchanges.map(exchangeTitle), ["Their offer · seq #1", "Their offer · seq #2", "Their offer · seq #3"]);
  assert.ok(model.exchanges.every((x) => x.result.ok && x.result.text === "answered"));
  assert.ok(model.initial);

  assert.deepEqual(model.streams.map((r) => r.key), ["audio:0", "video:0"]);
  const audio = cells(model, "audio:0");
  assert.deepEqual(audio.map((c) => c.glyph), ["⇄", "←", "⇄"]);
  assert.deepEqual(audio.map((c) => c.changed), [null, "changed", "changed"]);
  assert.ok(audio.every((c) => c.state === "on" && c.codec === "PCMU 0"));

  // Our video track: Asterisk offers no video, so nothing is agreed for it.
  assert.ok(cells(model, "video:0").every((c) => c.state === "unused"));
});

test("the hold's SDP is marked against the offer before it", () => {
  const model = load("asterisk.jsonl");
  const x = model.exchanges[1];
  const pair = sdpPair(model, x);
  assert.equal(pair.offer.prev, model.exchanges[0].offer.sdp);
  assert.equal(pair.answer.prev, model.exchanges[0].answers[0].sdp);
  assert.equal(sdpPair(model, model.exchanges[0]).offer.prev, null);

  const index = mLineOf(x, row(model, "audio:0"));
  assert.equal(index, 0);
  const html = sdpHtml(sections(pair.offer.sdp).media[index], sections(pair.offer.prev).media[index]);
  assert.ok(html.includes("a=sendonly<em>was sendrecv</em>"), html);
  const answer = sdpHtml(sections(pair.answer.sdp).media[index], sections(pair.answer.prev).media[index]);
  assert.ok(answer.includes("a=recvonly<em>was sendrecv</em>"), answer);
});

test("our offer and Chrome's answer: one exchange of ours, audio and video both ways", () => {
  const model = load("weoffer.jsonl");
  assert.equal(model.exchanges.length, 1);
  const [x] = model.exchanges;
  assert.equal(x.by, "us");
  assert.equal(exchangeTitle(x), "Our offer");
  assert.equal(x.result.text, "answered");
  assert.equal(x.answers.length, 1);
  assert.equal(x.answers[0].isLocal, false);

  assert.equal(cells(model, "audio:0")[0].glyph, "⇄");
  assert.equal(cells(model, "video:0")[0].glyph, "⇄");
  assert.match(cells(model, "video:0")[0].codec, /^VP8 /);
  assert.equal(decisionOf(x, row(model, "video:0")).outcome, "Accepted");
  assert.equal(decisionOf(x, row(model, "video:0")).description, x.answers[0]);
});

test("Safari's offer with a data channel: a row for the data channels on its m-line", () => {
  const model = load("safari.jsonl");
  assert.deepEqual(model.streams.map((r) => r.key), ["audio:0", "video:0", DATA_KEY]);
  const data = row(model, DATA_KEY);
  assert.equal(data.mid, "2");
  assert.equal(data.mLine, 2);
  const [cell] = cells(model, DATA_KEY);
  assert.equal(cell.state, "on");
  assert.match(cell.codec, /^sctp · 1 channel$/);

  const [x] = model.exchanges;
  assert.equal(mLineOf(x, row(model, "video:0")), 1);
  assert.equal(mLineOf(x, data), 2);
  assert.equal(decisionOf(x, data), null);
  assert.equal(row(model, "video:0").mid, "1");
});

test("an offer with no codec in common is refused, and the exchange says so", () => {
  const model = load("nocodec.jsonl");
  const [x] = model.exchanges;
  assert.equal(x.result.ok, false);
  assert.match(x.result.text, /^offer refused: /);
});

// ---- Exchanges, from events made up for the purpose ----

const description = (isLocal, type, sequence, extra = {}) =>
  ({ event: "description", isLocal, type, sequence, result: "OK", sdp: "v=0\r\n", media: [], omitted: [], marks: [], ...extra });
const snapshot = (streams, extra = {}) => ({ event: "snapshot", snapshot: { streams, ...extra } });
const audio = (s) => ({ kind: "audio", index: 0, isRejected: false, agreed: [], ...s });

test("an offer, a provisional answer and the answer are one exchange", () => {
  const { exchanges } = exchangesOf([description(true, "offer", 1), description(false, "pranswer", 2), description(false, "answer", 3)]);
  assert.equal(exchanges.length, 1);
  assert.equal(exchanges[0].answers.length, 2);
  assert.equal(exchanges[0].result.text, "answered");
});

test("a provisional answer alone leaves the exchange open", () => {
  const { exchanges } = exchangesOf([description(true, "offer", 1), description(false, "pranswer", 2)]);
  assert.equal(exchanges[0].result.text, "provisional answer");
  assert.equal(exchangesOf([description(true, "offer", 1)]).exchanges[0].result.text, "no answer yet");
});

test("a rollback closes the exchange it undoes", () => {
  const { exchanges } = exchangesOf([description(false, "offer", 1), description(true, "rollback", 2), description(false, "offer", 3)]);
  assert.equal(exchanges.length, 2);
  assert.equal(exchanges[0].result.text, "rolled back");
  assert.equal(exchanges[1].result.text, "no answer yet");
});

test("an answer with no offer before it is an exchange of its own, titled by its side", () => {
  const { exchanges } = exchangesOf([description(false, "answer", 1, { source: "b.sdp" }), description(false, "answer", 2)]);
  assert.equal(exchanges.length, 2);
  assert.equal(exchanges[0].by, "us");
  assert.equal(exchangeTitle(exchanges[0]), "Their answer · b.sdp");
  assert.equal(exchanges[0].result.text, "answer");
});

test("a refused answer leaves the offer open for the next one", () => {
  const refused = description(false, "answer", 2, { result: "Error" });
  const { exchanges } = exchangesOf([description(true, "offer", 1), refused, description(false, "answer", 3)]);
  assert.equal(exchanges.length, 1);
  assert.equal(exchanges[0].result.ok, false);
  assert.equal(exchanges[0].result.text, "answer refused: Error");
});

test("snapshots, marks and notes go to the exchange they follow", () => {
  const events = [
    snapshot([audio({ localStatus: "SendRecv" })], { cause: "start" }),
    description(true, "offer", 1, { marks: ["S1: a mark"] }),
    snapshot([audio({ localStatus: "SendRecv" })]),
    { event: "note", text: "a note", marks: ["S2: another"] },
  ];
  const { exchanges, initial } = exchangesOf(events);
  assert.equal(initial.cause, "start");
  assert.deepEqual(exchanges[0].marks, ["S1: a mark", "S2: another"]);
  assert.equal(exchanges[0].notes.length, 1);
  assert.equal(exchanges[0].snapshot.streams.length, 1);
});

test("sdp lab's peer: the other session's streams, the last before the next exchange, carried on until there's another", () => {
  const peer = (status) => ({ event: "peer", snapshot: { streams: [audio({ mid: "0", localStatus: status })] } });
  const events = [
    peer("SendRecv"),
    description(true, "offer", 1), description(false, "answer", 2), peer("RecvOnly"), peer("SendOnly"),
    description(false, "offer", 3), description(true, "answer", 4),
  ];
  const { exchanges } = exchangesOf(events);
  assert.equal(exchanges[0].peer.streams[0].localStatus, "SendOnly");
  assert.equal(exchanges[1].peer.streams[0].localStatus, "SendOnly");
  assert.equal(exchangesOf([peer("SendRecv"), description(true, "offer", 1)]).exchanges[0].peer.streams[0].localStatus, "SendRecv");
  assert.equal(exchangesOf([description(true, "offer", 1)]).exchanges[0].peer, null);
});

test("the peer's stream for one of ours is the one with its mid, or else its kind and index", () => {
  const theirs = { streams: [audio({ index: 0, mid: "1" }), audio({ index: 1, mid: "0" })] };
  assert.equal(peerStreamOf(theirs, { mid: "0" }, { key: "audio:0" }).index, 1);
  assert.equal(peerStreamOf(theirs, null, { key: "audio:0" }).index, 0);
  assert.equal(peerStreamOf(theirs, { mid: "9" }, { key: "video:0" }), null);
  assert.equal(peerStreamOf(null, null, { key: "audio:0" }), null);
});

// ---- Cells, from made-up snapshots ----

const model = (events) => buildModel({ header: {}, events });

test("our offer not yet answered is pending", () => {
  const m = model([description(true, "offer", 1), snapshot([audio({ localStatus: "SendRecv", sending: { payloadType: 0, rtpmap: "PCMU/8000" } })])]);
  const [cell] = cells(m, "audio:0");
  assert.equal(cell.state, "pending");
  assert.equal(cell.glyph, "…");
  assert.equal(cell.codec, "PCMU 0");
});

test("a rejected stream says why", () => {
  const decision = { mLineIndex: 0, kind: "audio", streamIndex: 0, outcome: "Rejected", rejectReason: "no codec in common" };
  const m = model([
    description(false, "offer", 1, { media: [decision] }),
    snapshot([audio({ localStatus: "SendRecv", remoteStatus: "SendRecv", isRejected: true })]),
  ]);
  const [cell] = cells(m, "audio:0");
  assert.equal(cell.state, "rejected");
  assert.equal(cell.glyph, "✕");
  assert.ok(cell.badges.includes("rejected"));
  assert.match(cell.title, /no codec in common/);
});

test("a cell is changed when what's sent or agreed changes, and new when the stream is", () => {
  const pcmu = { payloadType: 0, rtpmap: "PCMU/8000" }, pcma = { payloadType: 8, rtpmap: "PCMA/8000" };
  const on = (sending) => audio({ localStatus: "SendRecv", remoteStatus: "SendRecv", sending, agreed: [sending] });
  const video = { kind: "video", index: 0, isRejected: false, localStatus: "SendRecv", remoteStatus: "SendRecv", agreed: [] };
  const m = model([
    description(false, "offer", 1), snapshot([on(pcmu)]),
    description(false, "offer", 2), snapshot([on(pcmu)]),
    description(false, "offer", 3), snapshot([on(pcma), video]),
  ]);
  assert.deepEqual(cells(m, "audio:0").map((c) => c.changed), [null, null, "changed"]);
  assert.deepEqual(cells(m, "video:0").map((c) => c.state), ["absent", "absent", "on"]);
  assert.equal(cells(m, "video:0")[2].changed, "new");
});

test("a declined m-line and a placeholder track are badges", () => {
  const decision = { mLineIndex: 0, kind: "audio", streamIndex: 0, outcome: "Declined", createsPlaceholderTrack: true };
  const m = model([description(false, "offer", 1, { media: [decision] }), snapshot([audio({ localStatus: "Inactive", remoteStatus: "SendRecv" })])]);
  assert.deepEqual(cells(m, "audio:0")[0].badges, ["declined", "placeholder track"]);
});

// ---- What comes after an exchange, and the browser's side ----

test("a change after an exchange is its latest, not what it negotiated", () => {
  const change = (streams) => ({ ...snapshot(streams), cause: "change" });
  const m = model([
    change([audio({ localStatus: "SendRecv" })]),
    description(true, "offer", 1), snapshot([audio({ localStatus: "SendRecv" })]),
    change([audio({ localStatus: "Inactive" })]),
    description(false, "answer", 2), snapshot([audio({ localStatus: "SendRecv", remoteStatus: "SendRecv" })]),
    change([audio({ localStatus: "SendRecv", remoteStatus: "SendRecv", remoteSsrc: 7 })]),
    change([audio({ localStatus: "RecvOnly", remoteStatus: "SendRecv", remoteSsrc: 7 })]),
    description(true, "offer", 3), snapshot([audio({ localStatus: "RecvOnly", remoteStatus: "SendRecv", remoteSsrc: 7 })]),
  ]);
  assert.equal(m.exchanges.length, 2);
  assert.equal(m.initial.streams.length, 1);
  assert.equal(m.exchanges[0].snapshot.streams[0].localStatus, "SendRecv");
  assert.equal(m.exchanges[0].later.streams[0].localStatus, "RecvOnly");
  assert.equal(m.exchanges[0].later.streams[0].remoteSsrc, 7);
  assert.equal(m.exchanges[1].later, null);
  assert.equal(cells(m, "audio:0")[0].glyph, "⇄");
});

test("the browser's report stays with an exchange until the next one's", () => {
  const says = (signalingState, transceivers = []) => ({ event: "peer", browser: { browser: "Chrome 143", signalingState, transceivers } });
  const audio0 = { mid: "0", kind: "audio", currentDirection: "sendrecv" };
  const m = model([
    says("stable"),
    description(true, "offer", 1), snapshot([audio({ mid: "0", localStatus: "SendRecv" })]),
    description(false, "answer", 2), snapshot([audio({ mid: "0", localStatus: "SendRecv", remoteStatus: "SendRecv" })]),
    says("stable", [audio0]),
    description(true, "offer", 3), snapshot([audio({ mid: "0", localStatus: "SendRecv", remoteStatus: "SendRecv" })]),
  ]);
  assert.equal(m.browser.browser, "Chrome 143");
  assert.deepEqual(m.exchanges.map((x) => x.browser.transceivers.length), [1, 1]);
  assert.equal(m.exchanges[0].peer, null);
  assert.equal(transceiverOf(m.exchanges[0].browser, row(m, "audio:0")).currentDirection, "sendrecv");
  assert.equal(transceiverOf(m.exchanges[0].browser, { mid: null }), null);
  assert.equal(transceiverOf(null, { mid: "0" }), null);
  assert.equal(model([description(true, "offer", 1), snapshot([])]).browser, null);
});

// ---- SDP ----

test("an m-line's extmaps are read with their IDs", () => {
  assert.deepEqual(extmapsOf("m=video 9 UDP/TLS/RTP/SAVPF 96\r\na=extmap:3/sendonly urn:x\r\na=extmap:12 urn:y\r\na=extmap-allow-mixed"),
    { "urn:x": 3, "urn:y": 12 });
  assert.deepEqual(extmapsOf(null), {});
});
