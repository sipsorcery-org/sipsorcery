// The SDP inspector's model: a trace (JSON lines, SdpTraceWriter.cs has the format) read into exchanges, the
// streams, and each stream's cell after each exchange. No DOM here, so Node can test it (the CLI's unit tests run
// test/SIPSorcery.Cli.UnitTest/SdpPage/*.test.mjs where Node is installed); inspector.js draws it.

import { sections } from "./sdpdiff.js";

export const FORMAT = "sipsorcery-sdp-trace";
export const VERSION = 1;

// ---- Reading ----

// A trace's text as { header, events }, or { error } for one that isn't a trace this page reads.
export function parseTrace(text) {
  const lines = String(text ?? "").split(/\r?\n/);
  let header = null;
  const events = [];
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].trim();
    if (!line) continue;
    let e;
    try { e = JSON.parse(line); } catch (err) { return { error: `Line ${i + 1} isn't JSON: ${err.message}` }; }
    if (!e || typeof e !== "object" || typeof e.event !== "string") return { error: `Line ${i + 1} has no event.` };
    if (!header) {
      if (e.event !== "header" || e.format !== FORMAT) return { error: `It doesn't start with a header: it isn't an SDP trace.` };
      if (!(e.version >= 1 && e.version <= VERSION)) return { error: `It's version ${e.version} of the trace format; this page reads up to ${VERSION}.` };
      header = e;
    } else {
      events.push(e);
    }
  }
  return header ? { header, events } : { error: "It's empty." };
}

// ---- Exchanges ----

const side = (e) => (e.isLocal ? "us" : "them");

// The descriptions grouped into exchanges, each an offer and what answered it: { n, by, offer, answers, rollback,
// descriptions, snapshot (the streams after it), peer, marks, notes, result }. A new offer starts one; an answer or
// provisional answer from the other side joins the open one, an OK answer closes it, and so does a rollback. An
// answer with no offer open (a trace that starts mid-call) is one on its own. The snapshot before any exchange is
// the model's initial one. later is our session as last written between this exchange and the next, for what goes on
// changing: ICE, DTLS, the SSRC received. It isn't what was negotiated: a direction set for the next offer is in it.
// peer is the far end's own view, as last written before the next exchange, or with none written since, the one
// before: in sdp lab's loopback the other session's streams, and in its browser mode browser is the page's report
// (peerreport.js).
export function exchangesOf(events) {
  const exchanges = [];
  let open = null, initial = null, initialPeer = null, initialBrowser = null;
  const start = (by) => {
    const x = { n: exchanges.length + 1, by, offer: null, answers: [], rollback: null, descriptions: [], snapshot: null, later: null, peer: null, browser: null, marks: [], notes: [], closed: false };
    exchanges.push(x);
    return x;
  };
  for (const e of events) {
    if (e.event === "description") {
      if (e.type === "offer") {
        open = start(side(e));
        open.offer = e;
        open.closed = e.result !== "OK";
      } else if (e.type === "rollback") {
        if (!open || open.closed) open = start(side(e));
        open.rollback = e;
        open.closed = true;
      } else {
        if (!open || open.closed || open.by === side(e)) { open = start(e.isLocal ? "them" : "us"); }
        open.answers.push(e);
        if (e.type === "answer" && e.result === "OK") open.closed = true;
      }
      open.descriptions.push(e);
      open.marks.push(...(e.marks ?? []));
    } else if (e.event === "snapshot" && e.snapshot && e.cause === "change") {
      if (open) open.later = e.snapshot; else initial = e.snapshot;
    } else if (e.event === "snapshot" && e.snapshot) {
      if (open) { open.snapshot = e.snapshot; open.later = null; } else initial = e.snapshot;
    } else if (e.event === "peer" && e.snapshot) {
      if (open) open.peer = e.snapshot; else initialPeer = e.snapshot;
    } else if (e.event === "peer" && e.browser) {
      if (open) open.browser = e.browser; else initialBrowser = e.browser;
    } else if (e.event === "note") {
      if (open) { open.notes.push(e); open.marks.push(...(e.marks ?? [])); }
    }
  }
  let peer = initialPeer, browser = initialBrowser;
  for (const x of exchanges) {
    x.result = resultOf(x);
    x.peer = x.peer ?? peer;
    peer = x.peer;
    x.browser = x.browser ?? browser;
    browser = x.browser;
  }
  return { exchanges, initial, browser };
}

// What came of an exchange, in a few words, and whether it went as it should.
function resultOf(x) {
  const failed = x.descriptions.find((d) => d.result && d.result !== "OK");
  const answer = [...x.answers].reverse().find((d) => d.type === "answer");
  if (failed) return { ok: false, text: `${failed === x.offer ? "offer" : failed.type} refused: ${failed.result}` };
  if (x.rollback) return { ok: true, text: "rolled back" };
  if (!x.offer) return { ok: true, text: "answer" };
  if (!answer) return { ok: true, text: x.answers.length ? "provisional answer" : "no answer yet" };
  return { ok: true, text: "answered" };
}

// An exchange's name: its first description, whose it was, and where it came from.
export function exchangeTitle(x) {
  const first = x.offer ?? x.answers[0] ?? x.rollback;
  const what = x.offer ? "offer" : x.rollback && !x.answers.length ? "rollback" : "answer";
  const whose = first?.isLocal ? "Our" : "Their";
  return `${whose} ${what}${first?.source ? ` · ${first.source}` : ""}`;
}

// ---- Streams ----

const KIND_ORDER = { audio: 0, video: 1, text: 2, application: 3 };
export const DATA_KEY = "data";

// The streams across the trace, a row each: RTP streams by kind and index, as the library numbers them, and one
// row for the data channels if the session has SCTP. Ordered by m-line where it's known.
export function streamsOf(model) {
  const rows = new Map();
  const snaps = [model.initial, ...model.exchanges.map((x) => x.snapshot)].filter(Boolean);
  const order = [];
  for (const snap of snaps) {
    for (const s of snap.streams ?? []) {
      const key = `${s.kind}:${s.index}`;
      if (!rows.has(key)) { rows.set(key, { key, kind: s.kind, index: s.index, mid: null, mLine: null }); order.push(key); }
      const row = rows.get(key);
      if (s.mid != null) row.mid = s.mid;
      if (s.remoteMLineIndex != null) row.mLine = s.remoteMLineIndex;
    }
  }
  for (const x of model.exchanges) {
    for (const d of x.descriptions) {
      for (const m of d.media ?? []) {
        const row = rows.get(`${m.kind}:${m.streamIndex}`);
        if (row) { row.mLine = m.mLineIndex; if (m.mid != null) row.mid = m.mid; }
      }
    }
  }
  const hasData = snaps.some((s) => s.peerConnection?.dataChannels?.length)
    || model.exchanges.some((x) => x.descriptions.some((d) => dataSection(d.sdp) >= 0));
  if (hasData) {
    const mLine = model.exchanges.map((x) => x.descriptions.map((d) => dataSection(d.sdp)).find((i) => i >= 0)).find((i) => i >= 0);
    const mid = model.exchanges.map((x) => x.descriptions.map((d) => midOf(d.sdp, dataSection(d.sdp))).find(Boolean)).find(Boolean);
    rows.set(DATA_KEY, { key: DATA_KEY, kind: "data", index: 0, mid: mid ?? null, mLine: mLine ?? null });
    order.push(DATA_KEY);
  }
  return order.map((k) => rows.get(k)).sort((a, b) =>
    (a.mLine ?? 1000 + order.indexOf(a.key)) - (b.mLine ?? 1000 + order.indexOf(b.key)) || KIND_ORDER[a.kind] - KIND_ORDER[b.kind] || a.index - b.index);
}

// The m-line index of an SDP's m=application line, or -1.
export function dataSection(sdp) {
  return sections(sdp).media.findIndex((m) => m.startsWith("m=application"));
}

function midOf(sdp, index) {
  if (index < 0) return null;
  const m = /^a=mid:(\S+)/m.exec(sections(sdp).media[index] ?? "");
  return m ? m[1] : null;
}

// A stream's state in a snapshot.
export const streamIn = (snap, row) => (snap?.streams ?? []).find((s) => `${s.kind}:${s.index}` === row.key) ?? null;

// The other session's stream for one of ours, in loopback: the one with its mid, or else its kind and index.
export function peerStreamOf(peer, ours, row) {
  const streams = peer?.streams ?? [];
  return (ours?.mid != null ? streams.find((s) => s.mid === ours.mid) : null)
    ?? streams.find((s) => `${s.kind}:${s.index}` === row.key) ?? null;
}

// The browser's transceiver for one of our streams: the one with its mid. A stream with no mid has no m-line yet, so
// the browser can't have it.
export function transceiverOf(browser, row) {
  return row.mid == null ? null : (browser?.transceivers ?? []).find((t) => t.mid === row.mid) ?? null;
}

// ---- Cells ----

const SENDS = new Set(["SendRecv", "SendOnly"]);
const TAKES = new Set(["SendRecv", "RecvOnly"]);

// The direction pair at a glance: ⇄ both ways, → we send only, ← we receive only, ◦ neither. local is our
// direction and remote theirs, as each side's SDP has it: we send if we'd send and they'd take it.
export function glyphOf(local, remote) {
  const send = SENDS.has(local) && TAKES.has(remote);
  const receive = TAKES.has(local) && SENDS.has(remote);
  return send && receive ? "⇄" : send ? "→" : receive ? "←" : "◦";
}

const codecName = (f) => (f ? `${String(f.rtpmap ?? "").split("/")[0]} ${f.payloadType}` : "");

// What changes a cell's dot: its directions, whether it's rejected, the format sent, the agreed list and the
// telephone-event payload type.
const signature = (s) => s && JSON.stringify([s.localStatus, s.remoteStatus, s.isRejected, s.sending?.payloadType,
  (s.agreed ?? []).map((f) => f.payloadType), s.telephoneEventPayloadType]);

// A stream's cell after an exchange, against the one before (the first exchange's has nothing to change from):
// { state: absent|unused|pending|rejected|on, glyph, codec, changed: null|"new"|"changed", badges, title }.
export function cellOf(row, x, prevSnap) {
  if (row.key === DATA_KEY) return dataCellOf(x, prevSnap);
  const s = streamIn(x.snapshot, row);
  const before = streamIn(prevSnap, row);
  const decision = decisionOf(x, row);
  const badges = [];
  if (decision?.outcome === "Declined") badges.push("declined");
  if (decision?.createsPlaceholderTrack) badges.push("placeholder track");
  if (!s) return { state: "absent", glyph: "", codec: "", changed: null, badges, title: "Not in the session after this exchange." };
  const changed = x.n === 1 ? null : !before ? "new" : signature(before) !== signature(s) ? "changed" : null;
  if (s.isRejected) {
    return { state: "rejected", glyph: "✕", codec: "", changed, badges: ["rejected", ...badges],
      title: `Rejected${decision?.rejectReason ? `: ${decision.rejectReason}` : ""}.` };
  }
  if (!s.remoteStatus) {
    const offered = x.by === "us" && x.offer && !x.answers.some((a) => a.type === "answer" && a.result === "OK");
    return offered
      ? { state: "pending", glyph: "…", codec: codecName(s.sending), changed, badges, title: `Ours: ${s.localStatus ?? "none"}. Offered, not answered yet, so nothing is agreed.` }
      : { state: "unused", glyph: "–", codec: "", changed, badges, title: "Our track, in no m-line the far end has answered or offered: nothing is agreed for it." };
  }
  const glyph = glyphOf(s.localStatus, s.remoteStatus);
  return { state: "on", glyph, codec: codecName(s.sending), changed, badges,
    title: `Ours: ${s.localStatus}, theirs: ${s.remoteStatus}. ${GLYPH_TEXT[glyph]}${s.sending ? `, sending ${s.sending.rtpmap} (${s.sending.payloadType})` : ""}.` };
}

const GLYPH_TEXT = { "⇄": "Both ways", "→": "We send only", "←": "We receive only", "◦": "Neither way" };

function dataCellOf(x, prevSnap) {
  const pc = x.snapshot?.peerConnection;
  const index = x.descriptions.map((d) => dataSection(d.sdp)).find((i) => i >= 0) ?? -1;
  const lines = x.descriptions.map((d) => sections(d.sdp).media[index]).filter(Boolean);
  const rejected = lines.some((l) => /^m=application 0 /.test(l));
  const had = x.n > 1 && !!prevSnap?.peerConnection?.dataChannels?.length;
  if (!pc?.dataChannels?.length && !lines.length) return { state: "absent", glyph: "", codec: "", changed: null, badges: [], title: "No data channels." };
  if (rejected) return { state: "rejected", glyph: "✕", codec: "", changed: had ? "changed" : "new", badges: ["rejected"], title: "The m=application line has port 0." };
  const channels = pc?.dataChannels?.length ?? 0;
  return { state: "on", glyph: "⇄", codec: `sctp${channels ? ` · ${channels} channel${channels === 1 ? "" : "s"}` : ""}`,
    changed: had || x.n === 1 ? null : "new", badges: [], title: `SCTP ${pc?.sctpState ?? "not started"}, ${channels} data channel${channels === 1 ? "" : "s"}.` };
}

// The library's decision for a stream in an exchange: it records one for each m-line of the far end's descriptions.
export function decisionOf(x, row) {
  for (const d of [...x.descriptions].reverse()) {
    if (d.isLocal) continue;
    const m = (d.media ?? []).find((m) => `${m.kind}:${m.streamIndex}` === row.key);
    if (m) return { ...m, description: d };
  }
  return null;
}

// ---- SDP ----

// The m-line a stream has in an exchange's SDPs (m-lines keep their places through a session): from the library's
// decision if there is one, else the snapshot's, else the row's.
export function mLineOf(x, row) {
  if (row.key === DATA_KEY) return x.descriptions.map((d) => dataSection(d.sdp)).find((i) => i >= 0) ?? row.mLine;
  return decisionOf(x, row)?.mLineIndex ?? streamIn(x.snapshot, row)?.remoteMLineIndex ?? row.mLine;
}

// For each side of an exchange, its SDP and that side's previous one, to diff against: { offer, answer }, each
// { description, sdp, prev } or null.
export function sdpPair(model, x) {
  const all = model.exchanges.flatMap((y) => y.descriptions);
  const prevOf = (d) => {
    const before = all.slice(0, all.indexOf(d)).filter((p) => p.isLocal === d.isLocal && p.sdp && p.type !== "rollback");
    return before.length ? before[before.length - 1].sdp : null;
  };
  const answer = [...x.answers].reverse().find((d) => d.sdp) ?? null;
  const pack = (d) => (d?.sdp ? { description: d, sdp: d.sdp, prev: prevOf(d) } : null);
  return { offer: pack(x.offer), answer: pack(answer) };
}

// An m-line's a=extmap lines: { uri: id }.
export function extmapsOf(section) {
  const out = {};
  for (const line of String(section ?? "").split(/\r?\n/)) {
    const m = /^a=extmap:(\d+)(?:\/\S+)? (\S+)/.exec(line.trim());
    if (m) out[m[2]] = Number(m[1]);
  }
  return out;
}

// ---- All of it ----

// The model the page draws: { header, initial, exchanges, streams, browser }, browser being its last report.
export function buildModel(trace) {
  const { exchanges, initial, browser } = exchangesOf(trace.events);
  const model = { header: trace.header, initial, exchanges, streams: [], browser };
  model.streams = streamsOf(model);
  return model;
}

// The snapshot before an exchange: the previous exchange's, or the initial one.
export const snapshotBefore = (model, x) => (x.n > 1 ? model.exchanges[x.n - 2].snapshot : model.initial);
