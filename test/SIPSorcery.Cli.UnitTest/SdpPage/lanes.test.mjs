// Tests for lanes.js, the inspector's four lanes without the drawing. Run by SdpPageTests.cs with Node, with traces it
// has just written: lab.jsonl (a loopback lab: we offer, hold and resume, and then they offer), asterisk.jsonl (their
// offer, a hold and a resume), safari.jsonl (their offer with a data channel) and nocodec.jsonl (their offer, refused).

import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { parseTrace } from "./model.js";
import {
  answered, apply, atStep, cardsOf, chooseNotes, edit, firstState, follow, goTo, linesOf, linkOf, linksOf, markOf, move, pendingOf, pick,
  problemsOf, readTrace, reset, sayMark, SIDES, summaryOf, timelineOf, toggleExplain, toggleLink, togetherOf, type, wayOf,
} from "./lanes.js";
import { sayPackets } from "./packets.js";

const load = (name) => readTrace(parseTrace(readFileSync(new URL(`./${name}`, import.meta.url), "utf8")));
const lab = load("lab.jsonl"), asterisk = load("asterisk.jsonl"), nocodec = load("nocodec.jsonl");
const at = (model, h) => ({ ...firstState(model), ...atStep(model, h) });
const where = (s) => [s.ours, s.theirs];
const arrows = (model, s) => linksOf(model, s).map((k) => (k ? `${k.left ? "<" : ""}${k.left || k.right ? "=" : "x"}${k.right ? ">" : ""} ${k.label}` : null));
const HEADER = { event: "header", format: "sipsorcery-sdp-trace", version: 1, ours: { session: "RTPSession" }, theirs: { name: "x" } };
const made = (...events) => readTrace({ header: HEADER, events });
const SDP = (dir = "sendrecv", port = 5000) => `v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nc=IN IP4 127.0.0.1\r\nt=0 0\r\nm=audio ${port} RTP/AVP 0\r\na=${dir}\r\n`;
const description = (isLocal, type, more = {}) => ({ event: "description", isLocal, type, sdp: type === "rollback" ? null : SDP(), result: "OK", ...more });
const snapshot = (localStatus, remoteStatus, more = {}) => ({ event: "snapshot", cause: "description", snapshot: { streams: [{ kind: "audio", index: 0, remoteMLineIndex: 0, localStatus, remoteStatus, sending: { rtpmap: "PCMU/8000" }, ...more }] } });

// ---- The trace ----

test("each side has its own SDPs, and a step is one of them", () => {
  assert.deepEqual([lab.ours.length, lab.theirs.length, lab.steps.length], [4, 4, 8]);
  assert.deepEqual(lab.steps.map((x) => `${x.side} ${x.type}`), ["ours offer", "theirs answer", "ours offer", "theirs answer", "ours offer", "theirs answer", "theirs offer", "ours answer"]);
  assert.equal(lab.webRtc, true);
  assert.equal(asterisk.webRtc, false);
});

test("a trace opens after its first exchange, and one that's being written at its end", () => {
  assert.deepEqual(where(firstState(lab, false)), [1, 1]);
  assert.deepEqual(where(firstState(lab, true)), [4, 4]);
  assert.deepEqual(where(firstState(made(), false)), [0, 0]);
  assert.deepEqual(where(firstState(made(description(true, "offer")), false)), [1, 0]);
});

test("the arrows are the library's streams after the exchange", () => {
  assert.deepEqual(arrows(lab, at(lab, 2)), ["<=> PCMU", "<=> VP8"]);
  assert.deepEqual(arrows(lab, at(lab, 3)), [null, null]);
  assert.deepEqual(arrows(lab, at(lab, 4)), ["=> PCMU", "<=> VP8"]);
  assert.deepEqual(arrows(asterisk, at(asterisk, 4)), ["<= PCMU"]);
  const safari = load("safari.jsonl");
  assert.equal(arrows(safari, at(safari, 2)).at(-1), "<=> data channel");

  // What the session has, and not what the texts look like.
  const odd = made(description(false, "offer"), description(true, "answer"), snapshot("SendOnly", "RecvOnly"));
  assert.deepEqual(arrows(odd, at(odd, 2)), ["=> PCMU"]);
  const none = made(description(false, "offer"), description(true, "answer"), snapshot("Inactive", "SendRecv"));
  assert.deepEqual(arrows(none, at(none, 2)), ["x no media"]);
  const shut = made(description(false, "offer"), description(true, "answer", { sdp: SDP("sendrecv", 0) }), snapshot("SendRecv", "SendRecv"));
  assert.deepEqual(arrows(shut, at(shut, 2)), ["x closed"]);
});

test("a snapshot from after the exchange doesn't change what it came to", () => {
  const model = made(description(false, "offer"), description(true, "answer"), snapshot("SendRecv", "SendRecv"), { ...snapshot("Inactive", "SendRecv"), cause: "change" });
  assert.deepEqual(arrows(model, at(model, 2)), ["<=> PCMU"]);
});

test("a refused offer says why, and nothing is agreed", () => {
  const s = firstState(nocodec), box = problemsOf(nocodec, s);
  assert.deepEqual(where(s), [0, 1]);
  assert.deepEqual([box.state, box.title], ["bad", "Negotiation failed"]);
  assert.match(box.items[0], /^Their offer was refused \(AudioIncompatible\): /);
  assert.deepEqual(arrows(nocodec, s), ["x not agreed"]);
  assert.equal(cardsOf(nocodec, s, "ours")[0], null);
});

test("an offer that's rolled back, a provisional answer and offers from both sides at once", () => {
  const model = made(description(true, "offer"), description(true, "rollback"), description(false, "offer"), description(true, "answer"), snapshot("SendRecv", "SendRecv"),
    description(true, "offer"), description(false, "pranswer"), description(false, "answer"));
  assert.equal(model.steps.length, 6);
  assert.equal(pendingOf(model, at(model, 1)).text, "Our offer was rolled back");
  assert.equal(pendingOf(model, at(model, 2)).text, "Their offer is waiting for our answer");
  assert.equal(pendingOf(model, at(model, 3)), null);
  assert.equal(timelineOf(model, at(model, 6), "theirs").steps[1].type, "early answer");
  for (let h = 1; h <= 6; h++) for (const side of SIDES) assert.doesNotThrow(() => linesOf(model, at(model, h), side));
});

// ---- Stepping ----

test("linked, each step is one SDP, and an offer waits for its answer", () => {
  let s = at(lab, 2);
  s = move(lab, s, "theirs", 1);
  assert.deepEqual(where(s), [2, 1]);
  assert.deepEqual(pendingOf(lab, s), { canApply: false, text: "Our offer is waiting for their answer" });
  assert.equal(problemsOf(lab, s).title, "Not negotiated yet");
  s = move(lab, s, "ours", 1);
  assert.deepEqual(where(s), [2, 2]);
  assert.equal(pendingOf(lab, s), null);
  assert.equal(problemsOf(lab, s).state, "fine");
  assert.deepEqual(where(move(lab, at(lab, 1), "ours", -1)), [1, 0]);
  assert.deepEqual(where(move(lab, at(lab, 8), "ours", 1)), [4, 4]);
  assert.deepEqual(where(goTo(lab, s, "ours", 4)), [4, 4]);
  assert.deepEqual(where(goTo(lab, s, "theirs", 4)), [3, 4]);
});

test("unlinked, a side goes by itself and waits for Apply", () => {
  let s = toggleLink(lab, at(lab, 2));
  s = move(lab, s, "ours", 1);
  assert.deepEqual(where(s), [2, 1]);
  assert.deepEqual(pendingOf(lab, s), { canApply: true, text: "Our SDP has changed" });
  assert.deepEqual(arrows(lab, s), [null, null]);
  s = move(lab, s, "theirs", 1);
  assert.equal(pendingOf(lab, s).text, "Both SDPs have changed");

  // The two were exchanged, so the trace has what came of them.
  const { state, ask } = apply(lab, s);
  assert.equal(ask, null);
  assert.deepEqual(arrows(lab, state), ["=> PCMU", "<=> VP8"]);
  assert.deepEqual(state.outcome, at(lab, 4).outcome);
});

test("Link carries on from where both sides are, and the side that's behind catches up", () => {
  const off = (ours, theirs) => ({ ...at(lab, 2), linked: false, ours, theirs });
  assert.deepEqual(where(toggleLink(lab, off(2, 1))), [2, 1]);
  assert.deepEqual(where(toggleLink(lab, off(3, 1))), [3, 3]);
  assert.deepEqual(where(toggleLink(lab, off(1, 4))), [4, 4]);
  assert.deepEqual(where(toggleLink(lab, off(0, 0))), [1, 0]);
});

test("every step can be shown, and applying what's shown changes nothing", () => {
  for (const model of [lab, asterisk, nocodec]) {
    for (let h = 1; h <= model.steps.length; h++) {
      const s = at(model, h);
      if (pendingOf(model, s)) continue;
      const { state, ask } = apply(model, s);
      assert.equal(ask, null);
      assert.deepEqual(state.outcome, s.outcome);
    }
  }
});

test("a trace that's being written is followed from its end, and only from there", () => {
  const events = parseTrace(readFileSync(new URL("./lab.jsonl", import.meta.url), "utf8"));
  const upTo = (n) => { let seen = 0; const i = events.events.findIndex((e) => e.event === "description" && ++seen > n); return readTrace({ header: events.header, events: i < 0 ? events.events : events.events.slice(0, i) }); };
  const before = upTo(4), s = firstState(before, true);
  assert.deepEqual(where(follow(before, lab, s)), [4, 4]);
  assert.deepEqual(where(follow(before, lab, move(before, s, "ours", -1))), [2, 1]);
  assert.deepEqual(where(follow(before, lab, { ...s, linked: false })), [2, 2]);
  assert.deepEqual(where(follow(before, lab, edit(before, s, "ours"))), [2, 2]);
});

// ---- Editing ----

test("an edited SDP goes to SIPSorcery, with the other side's", () => {
  let s = edit(lab, at(lab, 2), "theirs");
  assert.equal(timelineOf(lab, s, "theirs").locked, "Editing their SDP 1. Reset it to use the timeline.");
  assert.equal(timelineOf(lab, s, "ours").locked, null);
  assert.deepEqual(linkOf(s), { on: false, resting: true });
  assert.equal(move(lab, s, "theirs", 1), s);
  assert.equal(pendingOf(lab, s), null);

  s = type(s, "theirs", s.edits.theirs.replace("a=sendrecv", "a=recvonly"));
  assert.equal(pendingOf(lab, s).canApply, true);
  const { state, ask } = apply(lab, s);
  assert.deepEqual([ask.webRtc, ask.weOffer], [true, true]);
  assert.match(ask.theirs, /a=recvonly\r\n/);
  assert.match(ask.ours, /^v=0\r\n[\s\S]*\r\n$/);
  assert.equal(problemsOf(lab, state).title, "Asking SIPSorcery");
  assert.deepEqual(arrows(lab, state), [null, null]);

  const reply = { result: "OK", failureReason: null, marks: [], snapshot: { streams: [{ kind: "audio", remoteMLineIndex: 0, localStatus: "SendOnly", remoteStatus: "RecvOnly", sending: { rtpmap: "PCMU/8000" } }] } };
  assert.deepEqual(arrows(lab, answered(lab, state, state.asking, reply)), ["=> PCMU", "x not agreed"]);

  // One that comes after another Apply, or after Reset, is too late.
  const again = apply(lab, type(state, "theirs", state.edits.theirs + "\na=x:1")).state;
  assert.equal(answered(lab, again, state.asking, reply), again);
  const back = reset(lab, state, "theirs");
  assert.equal(answered(lab, back, state.asking, reply), back);
  assert.deepEqual(back.outcome, at(lab, 2).outcome);
});

test("SIPSorcery's refusal says whose SDP it was, and no answer from it says so", () => {
  const s = apply(lab, type(edit(lab, at(lab, 2), "theirs"), "theirs", "v=0")).state;
  const say = (reply) => problemsOf(lab, answered(lab, s, s.asking, reply));
  assert.deepEqual(say({ result: "VideoIncompatible", failureReason: "m= line 1 has nothing we can take", marks: [], snapshot: {} }).items[0], "Their answer was refused (VideoIncompatible): the video m= line has nothing we can take.");
  assert.equal(say({ result: "Error", failureReason: "Their SDP can't be read: it has no m= line.", marks: [], snapshot: null }).items[0], "Their SDP can't be read: it has no m= line.");
  assert.deepEqual([say({ error: "Gone." }).title, say({ error: "Gone." }).items[0]], ["SIPSorcery wasn’t asked", "Gone."]);
});

test("two offers, or two answers, have nothing to ask", () => {
  const s = apply(lab, { ...at(lab, 2), linked: false, ours: 1, theirs: 4 });
  assert.equal(s.ask, null);
  assert.equal(problemsOf(lab, s.state).items[0], "Both SDPs are offers, so neither has an answer.");
  assert.equal(problemsOf(lab, apply(lab, { ...at(lab, 2), linked: false, ours: 4, theirs: 1 }).state).items[0], "Both SDPs are answers, so neither has an offer.");
});

test("Reset goes back to the trace, and Link comes back unless that would move the other side", () => {
  const editing = type(edit(lab, at(lab, 2), "ours"), "ours", "v=0");
  assert.equal(markOf(lab, editing, "ours").state, "bad");
  const back = reset(lab, editing, "ours");
  assert.equal(linkOf(back).on, true);
  assert.deepEqual(back, at(lab, 2));

  const moved = reset(lab, move(lab, move(lab, editing, "theirs", 1), "theirs", 1), "ours");
  assert.deepEqual([where(moved), linkOf(moved).on], [[1, 3], false]);
  const both = reset(lab, edit(lab, editing, "theirs"), "ours");
  assert.deepEqual(linkOf(both), { on: false, resting: true });
});

test("an SDP that isn't valid is said as soon as it's typed", () => {
  const typed = (s, side) => type(edit(lab, s, side), side, s === null ? "" : "v=0\nhello");
  const s = typed(at(lab, 2), "theirs");
  assert.deepEqual([markOf(lab, s, "theirs").text, markOf(lab, s, "ours").text], ["Not valid, line 2", "Valid"]);
  assert.equal(problemsOf(lab, s).title, "Their SDP isn’t valid");
  assert.equal(problemsOf(lab, typed(s, "ours")).title, "Neither SDP is valid");
});

// ---- Problems ----

test("a departure from the standards isn't a failure, unless it stops the media", () => {
  const model = (...marks) => made(description(false, "offer"), description(true, "answer", { marks }), snapshot("SendRecv", "SendRecv"));
  const box = (...marks) => { const m = model(...marks); return problemsOf(m, at(m, 2)); };
  assert.equal(box().state, "fine");
  const odd = box("S16 RFC 4733 section 2.1: m= line 0 answers x.");
  assert.deepEqual([odd.state, odd.title, odd.items[0]], ["odd", "Agreed, with 1 departure from the standards", "Ours, RFC 4733 section 2.1: the audio m= line answers x."]);
  const bad = box("S16 RFC 4733 section 2.1: m= line 0 answers x.", "theirs RFC 4145 section 4.1: m= line 0 is a=setup:active in the offer and the answer, so DTLS can't start.");
  assert.deepEqual([bad.state, bad.title], ["bad", "Agreed, but it can’t work"]);
  assert.match(bad.items[0], /^Theirs, RFC 4145/);
  const offer = made(description(false, "offer", { marks: ["theirs RFC 3264 section 8: x."] }));
  assert.equal(problemsOf(offer, at(offer, 1)).title, "Their offer has 1 departure from the standards");
});

test("a call that ended because the browser's first stream was removed says so", () => {
  const sdp = (group, audio) => `v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=group:BUNDLE ${group}\r\nm=audio ${audio} RTP/AVP 0\r\nc=IN IP4 127.0.0.1\r\na=mid:0\r\nm=video 9 RTP/AVP 96\r\nc=IN IP4 127.0.0.1\r\na=mid:1\r\na=rtpmap:96 VP8/90000\r\n`;
  const exchange = (text) => [description(false, "offer", { sdp: text }), description(true, "answer", { sdp: text })];
  const transport = (connectionState) => ({ event: "transport", connectionState });
  const refused = description(false, "offer", { sdp: sdp("0 1", 9), result: "WrongSignalingState", failureReason: "The peer connection is closed." });
  const box = (model, h) => { const x = problemsOf(model, at(model, h)); return [x.state, x.title, x.items.length]; };

  const moved = made(...exchange(sdp("0 1", 9)), transport("connected"), ...exchange(sdp("1", 0)), transport("closed"), refused);
  assert.notEqual(box(moved, 2)[0], "bad");
  assert.deepEqual(box(moved, 4), ["bad", "The call ended", 1]);
  assert.deepEqual(box(moved, 5), ["bad", "The call had already ended", 2]);
  const items = problemsOf(moved, at(moved, 5)).items;
  assert.match(items[0], /first stream was removed/);
  assert.match(items[1], /^Their offer was refused \(WrongSignalingState\)/);

  // Another stream removed, a group in another order, and a hang-up: none is that.
  for (const [before, after] of [[sdp("1 0", 9), sdp("1", 0)], [sdp("0 1", 9), sdp("1 0", 9)], [sdp("0 1", 9), sdp("0 1", 9)]]) {
    const model = made(...exchange(before), ...exchange(after), transport("closed"), refused);
    assert.notEqual(box(model, 4)[1], "The call ended");
    assert.deepEqual(box(model, 5), ["bad", "Negotiation failed", 1]);
  }
});

// ---- The packets ----

const check = (severity, text, note) => ({ severity, text, note });
const counted = (ways, checks = [], more = {}) => ({ event: "observed", streams: [{ kind: "audio", index: 0, remoteMLineIndex: 0, in: ways[0], out: ways[1], checks, counters: {}, ...more }] });
// An exchange, what its streams came to, and what their packets did: [the arrow, its halves, its note], and the box.
function packetsOf(observed, statuses = ["SendRecv", "SendRecv"], marks = []) {
  const m = made(description(false, "offer"), description(true, "answer", { marks }), snapshot(...statuses), ...(observed ? [observed] : [])), s = at(m, 2);
  const [k] = linksOf(m, s), box = problemsOf(m, s);
  return { arrow: arrows(m, s)[0], halves: k.packets ? [k.packets.left, k.packets.right] : null, note: k.note ?? null, wrong: !!k.wrong, says: k.says, box: [box.state, box.title, ...box.items] };
}

test("a half of an arrow is solid once its packets are going", () => {
  const none = packetsOf(null);
  assert.deepEqual([none.arrow, none.halves, none.note, none.box], ["<=> PCMU", null, null, ["fine", "No problems"]]);

  const early = packetsOf(counted(["Waiting", "Waiting"]));
  assert.deepEqual([early.halves, early.note, early.box], [["hollow", "hollow"], "no packets yet", ["quiet", "Agreed, waiting for packets"]]);
  const half = packetsOf(counted(["Flowing", "Waiting"]));
  assert.deepEqual([half.halves, half.note, half.box[1]], [["solid", "hollow"], null, "Agreed, waiting for packets"]);
  const both = packetsOf(counted(["Flowing", "Flowing"]));
  assert.deepEqual([both.arrow, both.halves, both.note, both.says, both.box], ["<=> PCMU", ["solid", "solid"], null, "PCMU, both ways", ["fine", "No problems, and the packets match"]]);
  const oneWay = packetsOf(counted([undefined, "Flowing"]), ["SendOnly", "RecvOnly"]);
  assert.deepEqual([oneWay.arrow, oneWay.halves, oneWay.says], ["=> PCMU", [null, "solid"], "PCMU, from us to them"]);
});

test("packets that weren't agreed are red, even where no media was", () => {
  const checks = [check("Bad", "they’re still sending, although it was agreed that they wouldn’t.", "theirs wasn’t agreed")];
  const hold = packetsOf(counted(["Wrong", "Flowing"], checks), ["SendOnly", "RecvOnly"]);
  assert.deepEqual([hold.arrow, hold.halves, hold.note, hold.wrong], ["<=> PCMU", ["wrong", "solid"], "theirs wasn’t agreed", true]);
  assert.deepEqual(hold.box, ["bad", "1 problem with the packets", "Audio: they’re still sending, although it was agreed that they wouldn’t."]);
  assert.equal(hold.says, "PCMU, both ways, theirs wasn’t agreed");

  const inactive = packetsOf(counted(["Wrong", undefined], checks), ["Inactive", "Inactive"]);
  assert.deepEqual([inactive.arrow, inactive.halves], ["<= no media", ["wrong", null]]);
  assert.deepEqual(packetsOf(counted([undefined, undefined]), ["Inactive", "Inactive"]).halves, null);
});

test("the box has the worst of the packets first, and the standards' marks with them", () => {
  const quiet = [check("Bad", "nothing has gone out.", "none from us"), check("Odd", "nothing has come.", "none from them")];
  const x = packetsOf(counted(["Quiet", "Quiet"], quiet));
  assert.deepEqual([x.halves, x.note, x.wrong], [["hollow", "hollow"], "none from us", false]);
  assert.deepEqual(x.box, ["bad", "1 problem with the packets", "Audio: nothing has gone out.", "Audio: nothing has come."]);

  const odd = packetsOf(counted(["Quiet", "Flowing"], quiet.slice(1)), undefined, ["S16 RFC 4733 section 2.1: m= line 0 answers x."]);
  assert.deepEqual(odd.box, ["odd", "Agreed, with something to check", "Audio: nothing has come.", "Ours, RFC 4733 section 2.1: the audio m= line answers x."]);
  const marks = packetsOf(counted(["Flowing", "Flowing"]), undefined, ["S16 RFC 4733 section 2.1: m= line 0 answers x."]);
  assert.equal(marks.box[1], "Agreed, with 1 departure from the standards");
  const info = packetsOf(counted(["Flowing", "Idle"], [check("Info", "the lab can’t encode H264.", "none from us")]));
  assert.deepEqual(info.box, ["fine", "No problems, and the packets match", "Audio: the lab can’t encode H264."]);

  const parts = [{ kind: "video", mid: "0" }, { kind: "video", mid: "1" }];
  assert.deepEqual(sayPackets(counted(["Quiet", "Flowing"], quiet.slice(1), { kind: "video", remoteMLineIndex: undefined, mid: "1" }).streams, parts).odd, ["2nd video: nothing has come."]);
});

test("stepping back shows what the packets did then, and two SDPs that weren't exchanged have none", () => {
  const model = made(description(false, "offer"), description(true, "answer"), snapshot("SendRecv", "SendRecv"), counted(["Waiting", "Waiting"]), counted(["Flowing", "Flowing"]),
    description(false, "offer"), counted(["Quiet", "Quiet"]), description(true, "answer"), snapshot("SendRecv", "SendRecv"), counted(["Flowing", "Quiet"]));
  const halves = (s, m = model) => linksOf(m, s)[0]?.packets;
  assert.deepEqual(halves(at(model, 2)), { left: "solid", right: "solid" });
  assert.equal(halves(at(model, 3)), undefined);
  assert.deepEqual(halves(at(model, 4)), { left: "solid", right: "hollow" });

  const asked = apply(model, type(edit(model, at(model, 4), "theirs"), "theirs", SDP("sendonly").trim().replaceAll("\r", ""))).state;
  const reply = { result: "OK", failureReason: null, marks: [], snapshot: snapshot("SendRecv", "SendRecv").snapshot };
  const s = answered(model, asked, asked.asking, reply);
  assert.equal(arrows(model, s)[0], "<=> PCMU");
  assert.equal(halves(s), undefined);

  // They go on being counted while the page stays where it is.
  const more = made(description(false, "offer"), description(true, "answer"), snapshot("SendRecv", "SendRecv"), counted(["Quiet", "Flowing"]));
  assert.deepEqual(halves({ ...at(model, 2), linked: false }, more), { left: "hollow", right: "solid" });
});

test("a mark's m-lines go by their stream's name", () => {
  const streams = [{ kind: "audio" }, { kind: "video" }, { kind: "audio" }];
  assert.equal(sayMark("new RFC 1: m= line 1 and m= line 2, m= line 7.", streams), "Ours, RFC 1: the video m= line and the 2nd audio m= line, m= line 7.");
  assert.equal(sayMark("something else", streams), "something else");
});

// ---- What's shown ----

test("yellow is for what the last step changed, and strong for what changes a stream", () => {
  const changed = (s, side) => linesOf(lab, s, side).filter((l) => l.changed).map((l) => `${l.changed} ${l.text.split(" ")[0]}`);
  assert.deepEqual([changed(at(lab, 2), "ours"), changed(at(lab, 2), "theirs")], [[], []]);
  assert.ok(changed(at(lab, 3), "ours").includes("strong a=sendonly"));
  assert.deepEqual(changed(at(lab, 3), "theirs"), []);
  assert.ok(changed(at(lab, 4), "theirs").includes("strong a=recvonly"));
  assert.equal(linesOf(lab, at(lab, 3), "ours").filter((l) => l.goto).map((l) => l.text).join(), "a=sendonly");
  assert.deepEqual(cardsOf(lab, at(lab, 3), "ours").map((c) => c.turned), [true, false]);
});

test("a picked stream is brought into view, and the rest are dimmed", () => {
  const s = pick(at(lab, 2), 2), lines = linesOf(lab, s, "ours");
  assert.match(lines.find((l) => l.goto).text, /^m=video/);
  assert.ok(lines.filter((l) => l.stream === 1).every((l) => l.dim) && lines.filter((l) => l.stream === 2).every((l) => !l.dim));
  assert.equal(pick(s, 2).picked, null);
});

test("Explain is a summary in place of the SDP, or notes in it, or both sides together", () => {
  let s = at(lab, 4);
  assert.equal(wayOf(s, "ours"), null);
  s = toggleExplain(s, "ours");
  assert.equal(wayOf(s, "ours"), "summary");
  const facts = summaryOf(lab, s, "ours").sections.flatMap((x) => x.rows);
  assert.deepEqual(facts.filter((f) => f.changed).map((f) => `${f.topic}: ${f.text}`), ["Direction: Only sends"]);

  s = chooseNotes(s, "ours", true);
  assert.equal(wayOf(s, "ours"), "notes");
  const notes = linesOf(lab, s, "ours").flatMap((l) => l.notes);
  assert.equal(notes.length, facts.length + 1);
  assert.match(notes[0].topic, /^An offer with audio and video/);

  const both = togetherOf(lab, s);
  assert.deepEqual([both.ours, both.theirs], ["Our offer 2", "Their answer 2"]);
  assert.equal(edit(lab, s, "ours").explain.ours, false);
});

test("a timeline has every SDP of its side, and its arrows stop at the ends", () => {
  const x = timelineOf(lab, at(lab, 1), "ours");
  assert.deepEqual(x.steps.map((y) => y.type), ["offer", "offer", "offer", "answer"]);
  assert.deepEqual([x.first, x.last, x.steps[0].current, x.steps[1].reached], [true, false, true, false]);
  assert.equal(timelineOf(lab, at(lab, 8), "theirs").last, true);
  assert.equal(x.steps[3].says, "Our SDP 4 of 4, answer");
});
