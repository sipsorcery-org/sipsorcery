// The inspector's four lanes, without the drawing: a trace read into each side's SDPs in turn, where each side has been
// stepped to, and what the page shows for that. lanespage.js draws it. No DOM here, so Node can test it.
//
// What came of an offer and its answer is always SIPSorcery's: the trace has it for two that were exchanged, and for any
// other two (one edited here, or from different exchanges) the CLI is asked (SdpWhatIf.cs). This page only reads each
// SDP's own text.

import { DIRECTION, dirOf, kindOf, parse, sayError, streamsOf, tidy, validate, whichOf } from "./sdptext.js";
import { explain, factKey, gone, headline, sections, sideBySide } from "./explain.js";
import { sayPackets, streamAt, withPackets } from "./packets.js";

export const SIDES = ["ours", "theirs"];
const other = (side) => (side === "ours" ? "theirs" : "ours");
const each = (f) => ({ ours: f("ours"), theirs: f("theirs") });
const Our = { ours: "Our", theirs: "Their" }, our = { ours: "our", theirs: "their" };

// ---- The trace ----

// { webRtc, name (theirs), ours, theirs (each side's SDPs in order), steps (all of them in order) }. A step is
// { side, type: offer|answer, early (a provisional answer), text, result, reason, marks, snapshot (our streams after it),
// observed (what their packets did from then until the next one, or null if they weren't counted), withdrawn (an offer
// rolled back), ended (our connection closed after it, as the far end replaced its own), at: { ours, theirs } (how many
// each side has had by then) }.
export function readTrace({ header, events }) {
  const model = { webRtc: header.ours?.session === "RTCPeerConnection", name: header.theirs?.name ?? "the far end", ours: [], theirs: [], steps: [] };
  let last = null;
  for (const e of events) {
    if (e.event === "description" && e.type === "rollback") {
      const side = e.isLocal ? "ours" : "theirs", offer = [...model.steps].reverse().find((x) => x.side === side);
      if (offer?.type === "offer") { offer.withdrawn = true; offer.marks.push(...(e.marks ?? [])); }
    } else if (e.event === "description" && e.sdp) {
      const side = e.isLocal ? "ours" : "theirs";
      last = { side, type: e.type === "offer" ? "offer" : "answer", early: e.type === "pranswer", text: tidy(e.sdp), result: e.result ?? "OK", reason: e.failureReason ?? null, marks: [...(e.marks ?? [])], snapshot: null, observed: null, withdrawn: false, ended: false };
      model[side].push(last);
      last.at = each((x) => model[x].length);
      model.steps.push(last);
    } else if (e.event === "snapshot" && last && e.snapshot && e.cause !== "change") {
      last.snapshot = e.snapshot;
    } else if (e.event === "observed" && last && isDone(last)) {
      last.observed = e.streams;
    } else if (e.event === "transport" && last && e.connectionState === "closed") {
      last.ended = hasMoved(model.theirs);
    } else if (e.event === "note" && last && e.marks?.length) {
      last.marks.push(...e.marks);
    } else if (e.event === "peer" && e.browser?.browser) {
      model.name = e.browser.browser;
    }
  }
  return model;
}

// Whether the far end's last SDP closed the stream that was first in its BUNDLE group, and has another first. The group's
// connection is its first stream's, and a browser makes another when that's removed (RTCRtpTransceiver.stop). Nothing in
// the SDP says so, and SIPSorcery takes the old one closing for the browser hanging up.
function hasMoved(theirs) {
  const [was, now] = theirs.slice(-2).map((x) => /^a=group:BUNDLE (\S+)/m.exec(x.text)?.[1]);
  return !!was && !!now && was !== now && streamsOf(theirs.at(-1).text).some((x) => x.mid === was && !x.open);
}

// Whether something came of a step: an answer, or an offer that was refused.
const isDone = (step) => step.type === "answer" || step.result !== "OK";
const lastDone = (model, h) => { while (h > 0 && !isDone(model.steps[h - 1])) h--; return h; };
const textOf = (model, side, n) => (n < 1 ? "" : model[side][n - 1].text);
const typeOf = (model, side, n) => model[side][n - 1]?.type ?? null;

// What the trace has of a step that's done: { failed, result, reason, marks, snapshot, side and type (whose, and what was
// answered or refused), step (its number, from 1: its packets are still being counted if it's a lab's last) }.
function outcomeAt(model, h) {
  const step = model.steps[h - 1], marks = [...step.marks];
  if (step.type === "answer") {
    const offer = model.steps.slice(0, h - 1).reverse().find((x) => x.side !== step.side && x.type === "offer");
    marks.unshift(...(offer?.marks ?? []));
  }
  return { failed: step.result !== "OK", result: step.result, reason: step.reason, marks: [...new Set(marks)], snapshot: step.snapshot, side: step.side, type: step.type, step: h };
}

// ---- Where the page is ----

// A state: { ours, theirs (how many of its SDPs each side has been stepped to), edits (a side's text while it's edited,
// or null), applied ({ n, text } a side, what the arrows are for), base (a side's text before that, for what's changed),
// outcome (what came of what's applied), asking, linked, picked (a stream's place, from 1), explain, notes }.

// Linked, a step is one SDP: an offer waits until its answer is stepped to.
export function atStep(model, h) {
  const at = h ? model.steps[h - 1].at : { ours: 0, theirs: 0 }, done = lastDone(model, h), before = lastDone(model, done - 1);
  const then = done ? model.steps[done - 1].at : { ours: 0, theirs: 0 }, was = before > 0 ? model.steps[before - 1].at : null;
  return {
    ...at, applied: each((side) => ({ n: then[side], text: textOf(model, side, then[side]) })),
    base: each((side) => (was ? textOf(model, side, was[side]) : null)), outcome: done ? outcomeAt(model, done) : null, asking: false,
  };
}

// The page as it opens, linked: after a trace's first exchange, or at the end of one that's still being written.
export const firstState = (model, live) => ({
  ...atStep(model, live ? model.steps.length : model.steps.findIndex(isDone) + 1 || Math.min(1, model.steps.length)), edits: { ours: null, theirs: null }, linked: true, picked: null,
  explain: { ours: false, theirs: false, both: false }, notes: { ours: false, theirs: false },
});

// The step both sides are at, or null if no step has them where they are.
export function stepOf(model, s) {
  const at = model.steps[s.ours + s.theirs - 1]?.at;
  return s.ours + s.theirs === 0 ? 0 : at?.ours === s.ours && at.theirs === s.theirs ? s.ours + s.theirs : null;
}

export const nowOf = (model, s, side) => ({ n: s[side], text: s.edits[side] ?? textOf(model, side, s[side]) });
const isNew = (model, s, side) => s[side] !== s.applied[side].n || nowOf(model, s, side).text !== s.applied[side].text;
export const isPending = (model, s) => SIDES.some((side) => isNew(model, s, side));

// A side is stepped through the trace or it's being edited, never both: while it's edited its timeline is locked, and
// Link rests, since a linked step can move either side.
const editing = (s) => SIDES.some((side) => s.edits[side] !== null);
export const inStep = (s) => s.linked && !editing(s);
const isWaiting = (model, s) => { const h = stepOf(model, s); return inStep(s) && h > 0 && !isDone(model.steps[h - 1]); };

// ---- What the buttons do ----

// Each returns the state after it. The arrows either side of a timeline:
export function move(model, s, side, by) {
  if (s.edits[side] !== null) return s;
  if (inStep(s)) {
    const h = stepOf(model, s) + by;
    return h < 1 || h > model.steps.length ? s : { ...s, ...atStep(model, h) };
  }
  const n = s[side] + by;
  return n < 0 || n > model[side].length ? s : { ...s, [side]: n };
}

// A number on a timeline: linked, the moment that SDP was set.
export function goTo(model, s, side, n) {
  if (s.edits[side] !== null) return s;
  return inStep(s) ? { ...s, ...atStep(model, model.steps.indexOf(model[side][n - 1]) + 1) } : { ...s, [side]: n };
}

// Linking carries on from where both sides are, if a step has them there. Otherwise the side that's behind catches up.
export function toggleLink(model, s) {
  if (editing(s)) return s;
  if (s.linked) return { ...s, linked: false };
  let h = stepOf(model, s);
  if (h === null) {
    h = Math.max(...SIDES.map((side) => model.steps.indexOf(model[side][s[side] - 1]) + 1));
    if (!isDone(model.steps[h - 1]) && model.steps[h]?.type === "answer") h++;
  }
  return { ...s, linked: true, ...atStep(model, h || Math.min(1, model.steps.length)) };
}

export const edit = (model, s, side) => (s[side] < 1 ? s
  : { ...s, edits: { ...s.edits, [side]: textOf(model, side, s[side]) }, explain: { ...s.explain, [side]: false } });

export const type = (s, side, text) => (s.edits[side] === null ? s : { ...s, edits: { ...s.edits, [side]: text } });

// Back to the trace. Once neither side is being edited Link picks up again, unless the other side has been stepped to
// where a linked step wouldn't have it: then it's off, so that Reset moves nothing.
export function reset(model, s, side) {
  const next = { ...s, edits: { ...s.edits, [side]: null } };
  if (!s.linked || editing(next)) return next;
  const h = stepOf(model, next);
  return h === null ? { ...next, linked: false } : { ...next, ...atStep(model, h) };
}

export const pick = (s, at) => ({ ...s, picked: s.picked === at ? null : at });
export const toggleExplain = (s, which) => ({ ...s, explain: { ...s.explain, [which]: !s.explain[which] } });
export const chooseNotes = (s, side, on) => ({ ...s, notes: { ...s.notes, [side]: on } });

// More of a trace that's being written: the page follows it while it's linked and at the end.
export function follow(before, model, s) {
  return inStep(s) && stepOf(before, s) === before.steps.length ? { ...s, ...atStep(model, model.steps.length) } : s;
}

// Apply: { state, ask }. Two SDPs that were exchanged have the trace's outcome. For any others ask is what to put to
// SIPSorcery, whose reply goes to answered with the state's asking, or null where there's nothing to ask.
let asked = 0;
export function apply(model, s) {
  const applied = each((side) => nowOf(model, s, side)), base = each((side) => before(model, s, side));
  const next = { ...s, applied, base, outcome: null, asking: false };
  const h = stepOf(model, s), edited = SIDES.some((side) => applied[side].text !== textOf(model, side, s[side]));
  if (!edited && h && isDone(model.steps[h - 1])) return { state: { ...next, outcome: outcomeAt(model, h) }, ask: null };
  if (SIDES.some((side) => !s[side])) return { state: next, ask: null };

  const types = each((side) => typeOf(model, side, s[side]));
  if (types.ours === types.theirs) {
    const reason = types.ours === "offer" ? "Both SDPs are offers, so neither has an answer." : "Both SDPs are answers, so neither has an offer.";
    return { state: { ...next, outcome: { failed: true, reason, marks: [], snapshot: null } }, ask: null };
  }
  const sent = (side) => applied[side].text.split("\n").join("\r\n") + "\r\n";
  return { state: { ...next, asking: ++asked }, ask: { webRtc: model.webRtc, weOffer: types.ours === "offer", ours: sent("ours"), theirs: sent("theirs") } };
}

// SIPSorcery's reply to what Apply asked, or an { error }; one to a question that's been overtaken changes nothing.
export function answered(model, s, asking, reply) {
  if (!asking || s.asking !== asking) return s;
  if (reply.error) return { ...s, asking: false, outcome: { failed: true, unasked: true, reason: reply.error, marks: [], snapshot: null } };
  // It's their SDP that's set on a session with our streams, so it's theirs that's refused, unless it never got so far.
  const whose = reply.snapshot ? { side: "theirs", type: typeOf(model, "theirs", s.applied.theirs.n) } : {};
  return { ...s, asking: false, outcome: { failed: reply.result !== "OK", result: reply.result, reason: reply.failureReason ?? null, marks: reply.marks ?? [], snapshot: reply.snapshot ?? null, ...whose } };
}

// ---- What's shown ----

// Yellow is for what the last step or edit did: the text to compare a side's SDP with, or null for none. Until it's
// applied, only a side that has changed has one.
export function before(model, s, side) {
  if (!isPending(model, s)) return s.base[side];
  if (!isNew(model, s, side)) return null;
  return s[side] === s.applied[side].n ? s.applied[side].text : s[side] > 1 ? textOf(model, side, s[side] - 1) : null;
}

// A side's Explain is a summary in place of its SDP, or the same facts as notes in it: "summary", "notes" or null.
export const wayOf = (s, side) => (s[side] < 1 || !s.explain[side] ? null : s.notes[side] ? "notes" : "summary");

// An SDP's facts, each knowing if the last step or edit changed it.
function factsOf(model, s, side) {
  const { text } = nowOf(model, s, side), was = before(model, s, side), old = was ? new Set(explain(was).map(factKey)) : null;
  const facts = explain(text), lost = was ? gone(was, facts, streamsOf(text)) : [];
  return [...facts.map((f) => ({ ...f, changed: !!old && !old.has(factKey(f)) })), ...lost.map((f) => ({ ...f, changed: true }))];
}

// A side's summary: { head, sections: [{ title, key, rows: [{ topic, text, changed }] }] }.
export function summaryOf(model, s, side) {
  const { text } = nowOf(model, s, side);
  return { head: headline(text, typeOf(model, side, s[side])), sections: sections(streamsOf(text), factsOf(model, s, side)) };
}

// Both sides' summaries: { ours, theirs (their names), sections }.
export function togetherOf(model, s) {
  const now = each((side) => streamsOf(nowOf(model, s, side).text));
  const named = (side) => `${Our[side]} ${typeOf(model, side, s[side])} ${s[side]}${s.edits[side] === null ? "" : ", edited"}`;
  const streams = Array.from({ length: countOf(model, s) }, (_, i) => now.ours[i] ?? now.theirs[i]);
  return { ...each(named), sections: sections(streams, sideBySide(factsOf(model, s, "ours"), factsOf(model, s, "theirs"))) };
}

// A side's SDP, a line each: { n, text, key (its stream's colour), head (an m= line), error: null|"bad"|"ignored",
// changed: null|"strong"|"pale", dim (another stream is picked), notes, goto }. Strong is for a line that changes what
// its stream does. goto is on the one line to bring into view: what changed, or the picked stream.
export function linesOf(model, s, side) {
  if (!s[side]) return [];
  const { text } = nowOf(model, s, side), was = before(model, s, side), old = was ? parse(was) : null, parts = parse(text);
  const errors = new Map(validate(text).filter((e) => e.line !== null).reverse().map((e) => [e.line, e]));
  const notes = wayOf(s, side) === "notes" ? notesOf(model, s, side, parts, text.split("\n")) : new Map(), out = [];

  parts.forEach((part, i) => {
    const had = old ? new Set(old[i]?.lines ?? []) : null, turned = !!old && i > 0 && dirOf(part) !== dirOf(old[i]), opened = turned && !part.open !== !old[i]?.open;
    for (const line of part.lines) {
      const error = errors.get(out.length), head = line.startsWith("m="), changed = had !== null && !had.has(line);
      const matters = changed && (head ? opened : turned && DIRECTION.test(line));
      out.push({
        n: out.length + 1, text: line, key: i ? kindOf(part).key : "session", head, stream: i, error: !error ? null : error.ignored ? "ignored" : "bad",
        changed: !changed ? null : matters ? "strong" : "pale", dim: s.picked !== null && i !== s.picked, says: head || DIRECTION.test(line), turned, notes: notes.get(out.length) ?? [], goto: false,
      });
    }
  });

  const inStream = out.filter((l) => l.stream > 0 && (s.picked === null || l.stream === s.picked));
  const to = inStream.find((l) => l.changed && l.says && l.turned) ?? inStream.find((l) => l.changed && l.says) ?? inStream.find((l) => l.changed)
    ?? (s.picked === null ? null : inStream.find((l) => l.head));
  if (to) to.goto = true;
  return out;
}

// Explain's facts by the line each comes from: { topic, text, changed }.
function notesOf(model, s, side, parts, lines) {
  const notes = new Map([[0, [{ topic: headline(lines.join("\n"), typeOf(model, side, s[side])), text: "", changed: false }]]]);
  for (const f of factsOf(model, s, side)) {
    const from = parts[f.part]?.at ?? 0, to = f.part ? parts[f.part + 1]?.at ?? lines.length : lines.length, found = lines.slice(from, to).findIndex((x) => f.on.test(x));
    const at = found < 0 ? from : from + found;
    notes.set(at, [...(notes.get(at) ?? []), { topic: `${f.topic}${f.miss ? " (easy to miss)" : ""}: `, text: f.text, changed: f.changed }]);
  }
  return notes;
}

// Whether a side's SDP is valid by itself, for beside its title: null with no SDP, or { state: "fine"|"ignored"|"bad",
// text, line (to go to) }.
export function markOf(model, s, side) {
  if (!s[side]) return null;
  const first = validate(nowOf(model, s, side).text)[0];
  if (!first) return { state: "fine", text: "Valid", line: 0 };
  return first.ignored ? { state: "ignored", text: `Valid, line ${first.line + 1} ignored`, line: first.line }
    : { state: "bad", text: `Not valid${first.line === null ? "" : `, line ${first.line + 1}`}`, line: first.line ?? 0 };
}

export const countOf = (model, s) => Math.max(...SIDES.map((side) => streamsOf(nowOf(model, s, side).text).length));

// A side's streams, a card for each place: null for one that isn't in its SDP, or { name, key, open, dir, turned, codecs,
// picked }.
export function cardsOf(model, s, side) {
  const streams = streamsOf(nowOf(model, s, side).text), was = before(model, s, side), old = was ? streamsOf(was) : null;
  return Array.from({ length: countOf(model, s) }, (_, i) => {
    const part = streams[i];
    if (!part) return null;
    const { key, name } = kindOf(part), dir = dirOf(part), more = part.codecs.length - 3;
    return {
      name, key, open: !!part.open, dir, turned: !!old && dirOf(old[i]) !== dir, picked: s.picked === i + 1,
      codecs: !part.open ? "" : part.kind === "application" ? "SCTP" : part.codecs.slice(0, 3).join(", ") + (more > 0 ? ` and ${more} more` : ""),
    };
  });
}

const SENDS = new Set(["SendRecv", "SendOnly"]), TAKES = new Set(["SendRecv", "RecvOnly"]);

// What the packets did after what's applied, or null: two SDPs that weren't exchanged have none.
const observedOf = (model, s) => model.steps[s.outcome?.step - 1]?.observed ?? null;

// The arrows between the streams, from our session as it was after the exchange: { key, left (they send), right (we
// send), label, says, and with its packets counted, packets, note and wrong (packets.js) }, or null for one that isn't
// drawn, as nothing has come of these SDPs yet.
export function linksOf(model, s) {
  const then = each((side) => streamsOf(s.applied[side].text)), shown = !isPending(model, s) && !!s.outcome, observed = observedOf(model, s) ?? [];
  return Array.from({ length: countOf(model, s) }, (_, i) => (shown ? withPackets(arrowOf(s.outcome, then.ours[i], then.theirs[i], i), streamAt(observed, i, then.ours[i]?.mid)) : null));
}

function arrowOf(outcome, a, b, i) {
  const { key } = kindOf(a ?? b), none = (label) => ({ key, left: false, right: false, label, says: label });
  if (outcome.failed || !a || !b) return none("not agreed");
  if (!a.open || !b.open) return none("closed");
  const both = (label) => ({ key, left: true, right: true, label, says: `${label}, both ways` });
  if (a.kind === "application") return both("data channel");

  const stream = streamAt(outcome.snapshot?.streams ?? [], i, a.mid);
  if (!stream?.localStatus || !stream.remoteStatus) return none("not agreed");
  if (stream.isRejected) return none("closed");
  const right = SENDS.has(stream.localStatus) && TAKES.has(stream.remoteStatus), left = SENDS.has(stream.remoteStatus) && TAKES.has(stream.localStatus);
  if (!left && !right) return none("no media");
  const label = String((stream.sending ?? stream.agreed?.[0])?.rtpmap ?? "").split("/")[0] || "no codec";
  return left && right ? both(label) : { key, left, right, label, says: `${label}, ${right ? "from us to them" : "from them to us"}` };
}

// A standards mark in the page's words. It has its side or our number for it first, and m-lines by number, from 0.
export function sayMark(mark, streams) {
  const [, id, words] = /^(theirs|new|S\d+) ([\s\S]*)$/.exec(mark) ?? [null, null, mark];
  const text = sayLine(words, streams);
  return id ? `${id === "theirs" ? "Theirs" : "Ours"}, ${text}` : text;
}

function sayLine(words, streams) {
  return words.replace(/\bm= line (\d+)/g, (line, i) => {
    const stream = streams[+i];
    return stream ? `the ${[whichOf(streams, stream), kindOf(stream).name.toLowerCase()].filter(Boolean).join(" ")} m= line` : line;
  });
}

// What's wrong with the negotiation, or with the packets after it, for the box above Link: { state: "quiet"|"fine"|"odd"|
// "bad", title, items }. Bad is for one that failed, or can't work, or that a side isn't keeping to, and odd for one that
// SIPSorcery took though it isn't what the standards say, or with packets worth a look. An SDP that isn't valid is there
// as soon as it's typed.
export function problemsOf(model, s) {
  const quiet = (title) => ({ state: "quiet", title, items: [] }), bad = (title, items) => ({ state: "bad", title, items });
  const invalid = SIDES.map((side) => ({ side, errors: s[side] ? validate(nowOf(model, s, side).text).filter((e) => !e.ignored) : [] })).filter((x) => x.errors.length);
  const say = ({ errors }) => `${sayError(errors[0])}${errors.length > 1 ? `, and ${errors.length - 1} more` : ""}`;
  const saySide = (x) => `${Our[x.side]} SDP, ${say(x).replace(/^./, (y) => y.toLowerCase())}`;
  const sayMarks = (marks, streams) => marks.map((x) => sayMark(x, streams));

  if (isPending(model, s)) {
    if (invalid.length) return bad(invalid.length > 1 ? "Neither SDP is valid" : `${Our[invalid[0].side]} SDP isn’t valid`, invalid.length > 1 ? invalid.map(saySide) : invalid.map(say));
    const offer = isWaiting(model, s) ? model.steps[stepOf(model, s) - 1] : null;
    if (offer?.marks.length) return { state: "odd", title: `${Our[offer.side]} offer has ${departures(offer.marks.length)}`, items: sayMarks(offer.marks, streamsOf(offer.text)) };
    return quiet("Not negotiated yet");
  }
  if (s.asking) return quiet("Asking SIPSorcery");
  if (!s.outcome) return quiet("Not negotiated yet");

  const { failed, unasked, result, reason, side, type } = s.outcome;
  const streams = streamsOf(s.applied.ours.text || s.applied.theirs.text), breaks = s.outcome.marks.filter((x) => BREAKS.test(x));
  const items = [...sayMarks([...breaks, ...s.outcome.marks.filter((x) => !breaks.includes(x))], streams), ...invalid.map(saySide)];
  if (unasked) return bad("SIPSorcery wasn’t asked", [reason]);
  const what = side ? `${Our[side]} ${type} was refused${result ? ` (${result})` : ""}` : "", why = failed ? sayLine(reason ?? (what ? "" : result), streams) : "";
  const refusal = failed ? [`${what}${what && why ? ": " : ""}${why}`.replace(/([^.!?])$/, "$1.")] : [];
  const ended = model.steps.findIndex((x) => x.ended) + 1;
  if (ended && s.outcome.step >= ended) return bad(s.outcome.step > ended ? "The call had already ended" : "The call ended", [ENDED, ...refusal, ...items]);
  if (failed) return bad("Negotiation failed", [...refusal, ...items]);
  const packets = sayPackets(observedOf(model, s) ?? [], streams), more = [...packets.bad, ...packets.odd, ...items, ...packets.info];
  if (breaks.length) return bad("Agreed, but it can’t work", [...items, ...packets.bad, ...packets.odd, ...packets.info]);
  if (packets.bad.length) return bad(`${packets.bad.length} problem${packets.bad.length > 1 ? "s" : ""} with the packets`, more);
  if (packets.odd.length) return { state: "odd", title: "Agreed, with something to check", items: more };
  if (items.length) return { state: "odd", title: `Agreed, with ${departures(items.length)}`, items: more };
  if (packets.waiting) return { state: "quiet", title: "Agreed, waiting for packets", items: more };
  return { state: "fine", title: packets.flowing ? "No problems, and the packets match" : "No problems", items: more };
}

const ENDED = "The browser’s first stream was removed. The browser then replaced the connection all its streams share, which the SDP doesn’t say, "
  + "and SIPSorcery took the old one closing for a hang-up. Load the browser’s page again to start afresh.";

// The marks for what stops the media although both sides took it (SdpChecks.cs).
const BREAKS = /DTLS can't start|no format in common|answered a=setup:actpass/;
const departures = (n) => `${n} departure${n === 1 ? "" : "s"} from the standards`;

// What's in place of the arrows while the SDPs on show haven't been negotiated: null, or { text, canApply }.
export function pendingOf(model, s) {
  if (!isPending(model, s)) return null;
  if (isWaiting(model, s)) {
    const { side, withdrawn } = model.steps[stepOf(model, s) - 1];
    return { canApply: false, text: withdrawn ? `${Our[side]} offer was rolled back` : `${Our[side]} offer is waiting for ${our[other(side)]} answer` };
  }
  const changed = SIDES.filter((side) => isNew(model, s, side));
  return { canApply: true, text: changed.length > 1 ? "Both SDPs have changed" : `${Our[changed[0]]} SDP has changed` };
}

// A side's timeline: { first, last (whether the arrow either side of it is off), locked (why, if it's being edited), steps:
// [{ n, type, reached, current, says }] }.
export function timelineOf(model, s, side) {
  const n = s[side], count = model[side].length, locked = s.edits[side] !== null, h = inStep(s) ? stepOf(model, s) : null;
  return {
    first: locked || (h !== null ? h <= 1 : n === 0), last: locked || (h !== null ? h === model.steps.length : n === count),
    locked: locked ? `Editing ${our[side]} SDP ${n}. Reset it to use the timeline.` : null,
    steps: model[side].map((x, i) => ({
      n: i + 1, type: x.early ? "early answer" : x.type, reached: i < n, current: i + 1 === n, says: `${Our[side]} SDP ${i + 1} of ${count}, ${x.early ? "early answer" : x.type}`,
    })),
  };
}

// The Link button: { on, resting }.
export const linkOf = (s) => ({ on: inStep(s), resting: editing(s) });
