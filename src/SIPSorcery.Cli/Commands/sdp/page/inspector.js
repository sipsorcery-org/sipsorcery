// The SDP inspector's details page: draws model.js's model of a trace. The trace comes from the CLI that serves the page
// (trace.jsonl), or a file the user opens or drops; or, from sdp lab, as it's written, with the lab's controls
// (lab.js).

import { connectLab, renderLab, renderLabLog, wireLab } from "./lab.js";
import { buildModel, cellOf, DATA_KEY, decisionOf, exchangeTitle, extmapsOf, glyphOf, mLineOf, parseTrace, peerStreamOf, sdpPair, snapshotBefore, streamIn, transceiverOf } from "./model.js";
import { sdpHtml, sections } from "./sdpdiff.js";

const $ = (id) => document.getElementById(id);
const esc = (t) => String(t ?? "").replace(/[&<>"]/g, (ch) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[ch]));

let model = null;
let traceText = "", traceName = "trace.jsonl";
let liveTrace = null;     // sdp lab: the trace so far, read, and its header's line
let pickedN = null;       // the exchange picked
let pickedRow = null;     // the stream picked, by key
let tab = "state";
let saveUrl = null;
let live = null;          // sdp lab: { state }, while the page is a lab's
let first = null;         // sdp lab: its state before the page is live

// ---- Loading ----

async function loadServed() {
  try {
    const response = await fetch("trace.jsonl", { cache: "no-store" });
    if (!response.ok) throw new Error(String(response.status));
    const name = /filename="([^"]+)"/.exec(response.headers.get("Content-Disposition") ?? "")?.[1];
    show(await response.text(), name ?? "trace.jsonl");
  } catch {
    showEmpty();
  }
}

function show(text, name) {
  const trace = parseTrace(text);
  if (trace.error) {
    banner(`${name} isn't a trace this page reads. ${trace.error}`, true);
    if (!model) showEmpty(false);
    return;
  }
  traceText = text;
  traceName = name;
  model = buildModel(trace);
  pickedN = model.exchanges.length ? model.exchanges[model.exchanges.length - 1].n : null;
  pickedRow = model.streams[0]?.key ?? null;
  banner(trace.header.redacted ? null : `${name} isn't redacted: it has the addresses, ICE credentials and keys it was written with.`);
  $("empty").hidden = true;
  $("layout").hidden = false;
  if (saveUrl) URL.revokeObjectURL(saveUrl);
  saveUrl = URL.createObjectURL(new Blob([traceText], { type: "application/jsonl" }));
  Object.assign($("save"), { href: saveUrl, download: traceName, hidden: false });
  document.title = `SDP inspector · ${name}`;
  render();
}

// ---- sdp lab ----

async function loadLab() {
  const lab = await connectLab({
    lines: showLive,
    state: (state) => { if (live) { live.state = state; renderLab($("lab"), state); } else first = state; },
    status: (text) => banner(text, !!text),
  });
  if (!lab) return false;
  live = { state: first };
  $("lab").hidden = false;
  $("lab-log-card").hidden = false;
  $("open-label").hidden = true;
  Object.assign($("save"), { href: "trace.jsonl", hidden: false });
  renderLab($("lab"), live.state);
  wireLab($("lab"), lab, () => live.state, (state) => { live.state = state; renderLab($("lab"), state); });
  return true;
}

// More of the trace, drawn: the picked exchange follows the newest while it's the newest. Only what's new is read, as
// a browser's report comes every few seconds for as long as the lab runs.
function showLive(lines) {
  const headerLine = liveTrace?.headerLine ?? lines[0];
  const more = parseTrace([headerLine, ...(liveTrace ? lines : lines.slice(1))].join("\n"));
  if (more.error) return;
  liveTrace = { headerLine, header: more.header, events: [...(liveTrace?.events ?? []), ...more.events] };
  const trace = liveTrace;
  const following = !model || pickedN == null || pickedN === model.exchanges.length;
  model = buildModel(trace);
  traceName = trace.header.ours?.mode ? `sdp-lab-${trace.header.ours.mode}.jsonl` : "sdp-lab.jsonl";
  $("save").download = traceName;
  if (following) pickedN = model.exchanges.length ? model.exchanges[model.exchanges.length - 1].n : null;
  if (!model.streams.some((r) => r.key === pickedRow)) pickedRow = model.streams[0]?.key ?? null;
  $("empty").hidden = true;
  $("layout").hidden = false;
  document.title = `SDP lab · ${trace.header.theirs?.name ?? ""}`;
  render();
  renderLabLog($("lab-log"), trace.events, since);
}

function showEmpty(clearBanner = true) {
  if (clearBanner) banner(null);
  $("layout").hidden = true;
  $("empty").hidden = false;
}

function banner(text, error = false) {
  const b = $("banner");
  b.hidden = !text;
  b.textContent = text ?? "";
  b.classList.toggle("error", error);
}

function openFile(file) {
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => show(String(reader.result), file.name);
  reader.readAsText(file);
}

// ---- Drawing ----

const picked = () => model.exchanges.find((x) => x.n === pickedN) ?? null;
const rowOf = (key) => model.streams.find((r) => r.key === key) ?? null;

// Draws only what's changed: a live trace is drawn again every few seconds, and what's opened, scrolled or selected in
// a part that's the same stays as it was.
const drawn = new Map();
function setHtml(id, html) {
  if (drawn.get(id) === html) return;
  drawn.set(id, html);
  $(id).innerHTML = html;
}

// Our session as it was at the end of an exchange's time, for what goes on changing after it.
const latest = (x) => x?.later ?? x?.snapshot ?? null;

function render() {
  renderBar();
  renderExchanges();
  renderGrid();
  renderDetail();
}

function renderBar() {
  const h = model.header;
  if (live && !h.redacted) banner("This trace isn't redacted: it has the addresses, ICE credentials and keys of the session.");
  // A build's version has its commit after a +: the first nine characters of it say which.
  const short = (v) => String(v ?? "").replace(/\+([0-9a-f]{9})[0-9a-f]+/g, "+$1");
  $("tool").textContent = short(h.tool);
  $("tool").title = `${h.tool ?? ""}${h.library ? `, library ${h.library}` : ""}`;
  const ours = h.ours ?? {}, theirs = h.theirs ?? {};
  $("sides").innerHTML = `<b>SIPSorcery</b><span class="sub">${esc(ours.session ?? "")}${ours.profile?.name ? `, profile ${esc(ours.profile.name)}` : ""}</span>`
    + `<span aria-hidden="true">⇄</span><b>${esc((picked()?.browser ?? model.browser)?.browser ?? theirs.name ?? "the far end")}</b>`;
  const snap = latest(picked()) ?? model.initial;
  const pc = snap?.peerConnection;
  const chips = [];
  if (pc) {
    chips.push(`signalling ${pc.signalingState}`, `ICE ${pc.iceConnectionState}`);
    if (pc.isDtlsClient != null) chips.push(`DTLS ${pc.isDtlsClient ? "client" : "server"}`);
    if (pc.dataChannels?.length) chips.push(`SCTP ${pc.sctpState}`);
  }
  if (snap) chips.push(`media security: ${snap.secureMediaOption}`);
  if (snap?.requireRenegotiation) chips.push({ text: "renegotiation needed", warn: true });
  chips.push(h.redacted ? "redacted" : { text: "not redacted", warn: true });
  $("chips").innerHTML = chips.map((c) => (typeof c === "string" ? { text: c } : c))
    .map((c) => `<span class="chip mono${c.warn ? " warn" : ""}">${esc(c.text)}</span>`).join("");
}

// Time into the trace: "+0.012 s", "+1:05.2".
function since(at) {
  const ms = Date.parse(at) - Date.parse(model.header.at);
  if (!(ms >= 0)) return "";
  if (ms < 60000) return `+${(ms / 1000).toFixed(ms < 10000 ? 3 : 1)} s`;
  const m = Math.floor(ms / 60000);
  return `+${m}:${((ms % 60000) / 1000).toFixed(1).padStart(4, "0")}`;
}

function exchangeBadges(x) {
  const out = [];
  if (!x.result.ok) out.push(`<span class="badge bad">${esc(x.result.text)}</span>`);
  out.push(x.marks.length
    ? `<span class="badge warn">${x.marks.length} standards mark${x.marks.length === 1 ? "" : "s"}</span>`
    : `<span class="badge ok">standards: no conflict found</span>`);
  if (x.notes.length) out.push(`<span class="badge info">${x.notes.length} note${x.notes.length === 1 ? "" : "s"}</span>`);
  return out.join("");
}

function renderExchanges() {
  if (!model.exchanges.length) {
    setHtml("exchanges", `<p class="none panel">No descriptions in this trace${live ? " yet: Offer, on either side, starts an exchange" : ""}.</p>`);
    return;
  }
  setHtml("exchanges", model.exchanges.map((x) => {
    const first = x.descriptions[0];
    const how = x.descriptions.map((d) => `${d.isLocal ? "our" : "their"} ${d.type}`).join(", ");
    return `<button type="button" class="xch" data-n="${x.n}" aria-pressed="${x.n === pickedN}">`
      + `<span class="xch-n mono">#${x.n}</span><span class="xch-body">`
      + `<span class="xch-top"><b>${esc(exchangeTitle(x))}</b><span class="xch-at mono">${esc(since(first?.at))}</span></span>`
      + `<span class="xch-how">${esc(how)}${x.result.ok ? `: ${esc(x.result.text)}` : ""}</span>`
      + `<span class="badges">${exchangeBadges(x)}</span></span></button>`;
  }).join(""));
}

function streamLabel(row) {
  const where = [row.mid != null ? `mid ${row.mid}` : null, row.mLine != null ? `m-line ${row.mLine}` : null].filter(Boolean).join(" · ");
  const name = row.key === DATA_KEY ? "data channels" : `${row.kind} ${row.index}`;
  return { name, where };
}

function renderGrid() {
  if (!model.streams.length) {
    setHtml("grid", `<p class="none panel">No streams in this trace.</p>`);
    return;
  }
  const head = model.exchanges.map((x) =>
    `<th scope="col"><span class="col-h${x.n === pickedN ? " on" : ""}">#${x.n} ${esc(exchangeTitle(x).split(" · ")[0].toLowerCase())}</span></th>`).join("");
  const rows = model.streams.map((row) => {
    const { name, where } = streamLabel(row);
    const cells = model.exchanges.map((x) => {
      const c = cellOf(row, x, snapshotBefore(model, x));
      const on = x.n === pickedN && row.key === pickedRow;
      const label = `${name} after exchange ${x.n}: ${c.title}`;
      return `<td><button type="button" class="cell ${c.state}${x.n === pickedN ? " col-on" : ""}" data-n="${x.n}" data-row="${esc(row.key)}" `
        + `aria-pressed="${on}" title="${esc(c.title)}" aria-label="${esc(label)}">`
        + `<span class="cell-top"><span class="glyph" aria-hidden="true">${esc(c.glyph)}</span><span class="codec mono">${esc(c.codec)}</span>`
        + `${c.changed ? `<span class="dot" title="${c.changed === "new" ? "New in this exchange" : "Changed by this exchange"}"></span>` : ""}</span>`
        + (c.badges.length ? `<span class="badges">${c.badges.map((b) => `<span class="badge ${b === "rejected" ? "bad" : "info"}">${esc(b)}</span>`).join("")}</span>` : "")
        + `</button></td>`;
    }).join("");
    return `<tr><th scope="row" class="stream"><b>${esc(name)}</b><span class="sub mono">${esc(where || "no m-line yet")}</span></th>${cells}</tr>`;
  }).join("");
  setHtml("grid", `<table class="t grid"><thead><tr><th scope="col" class="stream">Stream</th>${head}</tr></thead><tbody>${rows}</tbody></table>`);
}

const TABS = [["state", "State"], ["sdp", "SDP"], ["decision", "Decision"], ["ext", "Extensions"]];

function renderDetail() {
  const x = picked(), row = rowOf(pickedRow);
  if (!x || !row) {
    setHtml("detail", `<p class="none panel">Pick a cell in the grid.</p>`);
    return;
  }
  const { name, where } = streamLabel(row);
  const flags = [];
  const failed = x.descriptions.filter((d) => d.result && d.result !== "OK");
  for (const d of failed) {
    flags.push(`<div class="flag bad"><b>${esc(d.isLocal ? "Our" : "Their")} ${esc(d.type)}: ${esc(d.result)}</b>${d.failureReason ? `<span>${esc(d.failureReason)}</span>` : ""}</div>`);
  }
  if (x.marks.length) {
    flags.push(`<div class="flag warn"><b>Standards marks in this exchange</b><ul>${x.marks.map((m) => `<li>${esc(m)}</li>`).join("")}</ul></div>`);
  }
  if (x.notes.length) {
    flags.push(`<div class="flag info"><b>Notes</b><ul>${x.notes.map((n) => `<li>${esc(n.text)}</li>`).join("")}</ul></div>`);
  }
  const body = { state: stateHtml, sdp: sdpTabHtml, decision: decisionHtml, ext: extensionsHtml }[tab](x, row);
  setHtml("detail", `<div class="detail-head"><h2>${esc(name)}${where ? ` · ${esc(where)}` : ""}</h2>`
    + `<span class="sub">after #${x.n}, ${esc(exchangeTitle(x))}: ${esc(x.result.text)}</span></div>`
    + (flags.length ? `<div class="flags">${flags.join("")}</div>` : "")
    + `<div class="tabs" role="tablist" aria-label="Details">${TABS.map(([id, label]) =>
      `<button type="button" class="tab" role="tab" id="tab-${id}" data-tab="${id}" aria-selected="${id === tab}" aria-controls="panel">${label}</button>`).join("")}</div>`
    + `<div class="panel" id="panel" role="tabpanel" aria-labelledby="tab-${tab}">${body}</div>`);
}

// A list of key and value rows, with headings: [["heading"], [key, valueHtml], …]. Rows whose value is null go.
function kv(rows) {
  return `<dl class="kv">${rows.filter((r) => r.length === 1 || r[1] != null).map((r) =>
    r.length === 1 ? `<h3>${esc(r[0])}</h3>` : `<dt>${esc(r[0])}</dt><dd>${r[1]}</dd>`).join("")}</dl>`;
}

const yes = (b) => (b ? "yes" : "no");
const list = (items) => (items?.length ? items.map(esc).join(", ") : "none");

function formatHtml(f, remote = false) {
  const parts = [`<span class="mono">${esc(f.payloadType)} ${esc(f.rtpmap)}</span>`];
  if (f.fmtp) parts.push(`fmtp <span class="mono">${esc(f.fmtp)}</span>`);
  if (remote && f.remoteFmtp != null && f.remoteFmtp !== (f.fmtp ?? "")) parts.push(`theirs <span class="mono">${esc(f.remoteFmtp || "none")}</span>`);
  if (f.rtcpFeedback?.length) parts.push(`fb ${esc(f.rtcpFeedback.join(", "))}`);
  if (f.isInRemote === false) parts.push("not in their SDP");
  return `<span class="fmt">${parts.join(" · ")}</span>`;
}

function stateHtml(x, row) {
  const snap = x.snapshot;
  if (row.key === DATA_KEY) return dataStateHtml(x);
  const s = streamIn(snap, row);
  if (!s) return `<p class="none">${esc(row.kind)} ${row.index} isn't in the session after this exchange.</p>`;
  const glyph = s.remoteStatus ? glyphOf(s.localStatus, s.remoteStatus) : null;
  // The transport and the SSRC received come after the exchange.
  const now = streamIn(latest(x), row) ?? s;
  return compareHtml(x, row, s, now) + kv([
    ["Directions"],
    ["Ours", esc(s.localStatus ?? "none") + (s.localStatusBeforeAnswer ? ` (offered as ${esc(s.localStatusBeforeAnswer)})` : "")],
    ["Theirs", esc(s.remoteStatus ?? "none: not in their SDP")],
    ["So", glyph ? esc({ "⇄": "both ways", "→": "we send only", "←": "we receive only", "◦": "neither way" }[glyph]) : "nothing agreed"],
    ["Rejected", yes(s.isRejected)],
    ["Formats"],
    ["Agreed", s.agreed?.length ? s.agreed.map((f) => formatHtml(f, true)).join("") : "none"],
    ["Sending", s.sending ? formatHtml(s.sending) : "nothing"],
    ["Codec preferences", s.codecPreferences?.length ? s.codecPreferences.map((f) => formatHtml(f)).join("") : null],
    ["Telephone events", s.telephoneEventPayloadType != null ? `payload type ${esc(s.telephoneEventPayloadType)}${s.offeredTelephoneEventPayloadType ? `, theirs ${esc(s.offeredTelephoneEventPayloadType)}` : ""}` : "none"],
    ["FEC", s.fec ? `RED ${esc(s.fec.redPayloadType)}, ULPFEC ${esc(s.fec.ulpfecPayloadType)}, over ${esc(s.fec.mediaPayloadType)}` : "off"],
    ["Feedback", `NACK ${s.isNackAgreed ? "agreed" : "not agreed"}, key frames ${s.canRequestKeyFrame ? "can be asked for" : "can't be asked for"}`],
    ["Transport"],
    ["Media to", esc(now.destination ?? "nowhere yet")],
    ["RTCP to", esc(now.controlDestination ?? "nowhere yet")],
    ["RTCP", now.isRtcpOpen == null ? null : now.isRtcpOpen ? "open" : "closed"],
    ["Security", esc(now.security)],
    ["Header extensions", s.headerExtensions?.length ? `${s.headerExtensions.length}: see Extensions` : "none"],
    ["SSRCs"],
    ["Ours", esc(s.localSsrc ?? "none")],
    ["In their SDP", list(s.remoteSdpSsrcs)],
    ["Received", esc(now.remoteSsrc ?? "none")],
    ["Session"],
    ["Media security", esc(snap.secureMediaOption)],
    ["Renegotiation needed", yes(snap.requireRenegotiation)],
    ["Their SDP version", esc(snap.remoteDescriptionVersion ?? "none")],
    ...pcRows(latest(x).peerConnection),
    ...peerRows(x, row, s),
  ]) + `<p class="note">What was agreed, as the library has it after the exchange${x.later ? ", and the transport as it was last" : ""}. ${x.browser
    ? "The browser's column is what it says of itself, from its transceivers, getParameters() and getStats(). The lab negotiates and sends no media of its own, so the browser receives none."
    : x.peer
      ? "In loopback the far end is another session of the library, so its view is under Their session: two copies of the same code agree on their shared mistakes."
      : model.header.ours?.mode ? "Nothing here counts the packets sent or received." : "A trace written offline has no packets, so nothing here says what was sent or received."}</p>`;
}

// ---- What the browser says ----

const rtpText = (r) => `${r.rtpmap ? `<span class="mono">${esc(r.payloadType)} ${esc(r.rtpmap)}</span>` : "no codec yet"}, SSRC ${esc(r.ssrc)}${r.rid ? `, RID ${esc(r.rid)}` : ""}: `
  + `${esc(r.packets.toLocaleString())} packets${r.lost ? `, ${esc(r.lost)} lost` : ""}${r.flowing ? "" : r.packets ? ", none now" : ""}`;
const rtpHtml = (list) => (list?.length ? list.map((r) => `<span class="fmt">${rtpText(r)}</span>`).join("") : null);
const codecsHtml = (list) => (list?.length ? list.map((f) => formatHtml(f)).join("") : null);
// What a transceiver can send and receive: one list if they're the same.
function transceiverCodecsHtml(t) {
  const sends = codecsHtml(t.sendCodecs), receives = codecsHtml(t.receiveCodecs);
  return !sends || !receives || sends === receives ? sends ?? receives : `<span class="fmt">to send:</span>${sends}<span class="fmt">to receive:</span>${receives}`;
}
const candidateText = (c) => (c ? [c.type, c.protocol, c.address != null ? `${c.address}:${c.port}` : `port ${c.port}`].filter(Boolean).join(" ") : null);

// A two-column table, ours and the browser's, for the things both sides have a view of. Rows whose values are both
// null go.
function sidesHtml(browser, rows) {
  return `<div class="scroll"><table class="t both"><thead><tr><th scope="col"></th><th scope="col">SIPSorcery</th><th scope="col">${esc(browser.browser ?? "The browser")} says</th></tr></thead><tbody>`
    + rows.filter((r) => r[1] != null || r[2] != null).map(([name, ours, theirs]) =>
      `<tr><th scope="row">${esc(name)}</th><td>${ours ?? "–"}</td><td>${theirs ?? "–"}</td></tr>`).join("") + `</tbody></table></div>`;
}

const connectionRows = (pc, b) => [
  ["Signalling", esc(pc?.signalingState), esc(b.signalingState)],
  ["ICE", esc(pc?.iceConnectionState), esc(b.iceConnectionState + (b.transport?.iceRole ? `, ${b.transport.iceRole}` : ""))],
  ["DTLS", esc(pc ? `${pc.isDtlsComplete ? "handshake done" : "not done"}${pc.isDtlsClient == null ? "" : pc.isDtlsClient ? ", client" : ", server"}` : null),
    esc([b.transport?.dtls ?? "no transport yet", b.transport?.dtlsRole].filter(Boolean).join(", "))],
];

function compareHtml(x, row, s, now) {
  const b = x.browser;
  if (!b) return "";
  const t = transceiverOf(b, row);
  const pc = latest(x)?.peerConnection;
  if (!t) {
    return `<p class="flag info">${esc(b.browser)} has no transceiver for it${row.mid == null ? ": it has no mid yet, so no m-line" : ` (mid ${esc(row.mid)})`}.</p>`
      + sidesHtml(b, connectionRows(pc, b));
  }
  const off = t.encodings?.length && t.encodings.every((e) => e.active === false);
  return sidesHtml(b, [
    ["Direction agreed", s.remoteStatus ? `${esc(s.localStatus)}, theirs ${esc(s.remoteStatus)}` : "nothing yet", esc(t.currentDirection ?? "nothing yet")],
    ["Direction wanted", esc(now.localStatusBeforeAnswer ?? now.localStatus ?? "none"), esc(t.direction)],
    ["Its track", null, t.hasTrack ? off ? "one, its encoding turned off" : "one" : "none: it has nothing to send"],
    ["Codecs", codecsHtml(s.agreed) ?? "none agreed", transceiverCodecsHtml(t) ?? "none yet"],
    ["We send", s.sending ? `<span class="mono">${esc(s.sending.payloadType)} ${esc(s.sending.rtpmap)}</span>, SSRC ${esc(s.localSsrc ?? "none")}` : null, rtpHtml(t.in) ?? "nothing received"],
    ["They send", now.remoteSsrc != null ? `SSRC ${esc(now.remoteSsrc)} received` : "nothing received", rtpHtml(t.out) ?? "nothing sent"],
    ...connectionRows(pc, b),
    ["SRTP", esc(now.security), esc(b.transport?.srtpCipher ?? null) || null],
    ["Media goes", now.destination ? `to ${esc(now.destination)}` : null, b.transport?.local
      ? `from ${esc(candidateText(b.transport.local))} to ${esc(candidateText(b.transport.remote) ?? "?")}` : null],
  ]);
}

// In loopback: the stream as the other session has it.
function peerRows(x, row, s) {
  if (!x.peer) return [];
  const p = peerStreamOf(x.peer, s, row);
  if (!p) return [["Their session"], ["This stream", "not in their session"]];
  return [
    ["Their session"],
    ["Their stream", `${esc(p.kind)} ${esc(p.index)}${p.mid != null ? `, mid ${esc(p.mid)}` : ""}${p.isRejected ? ", rejected" : ""}`],
    ["Their direction", esc(p.localStatus ?? "none") + (p.localStatusBeforeAnswer ? ` (offered as ${esc(p.localStatusBeforeAnswer)})` : "")],
    ["Ours, as they have it", esc(p.remoteStatus ?? "none")],
    ["Agreed", p.agreed?.length ? p.agreed.map((f) => formatHtml(f, true)).join("") : "none"],
    ["Sending", p.sending ? formatHtml(p.sending) : "nothing"],
  ];
}

function pcRows(pc) {
  if (!pc) return [];
  return [
    ["Signalling", esc(pc.signalingState)],
    ["Local description", esc([pc.currentLocalDescription && `current ${pc.currentLocalDescription}`, pc.pendingLocalDescription && `pending ${pc.pendingLocalDescription}`].filter(Boolean).join(", ") || "none")],
    ["Remote description", esc([pc.currentRemoteDescription && `current ${pc.currentRemoteDescription}`, pc.pendingRemoteDescription && `pending ${pc.pendingRemoteDescription}`].filter(Boolean).join(", ") || "none")],
    ["ICE", `${esc(pc.iceConnectionState)}, connection ${esc(pc.connectionState)}`],
    ["DTLS", `${pc.isDtlsClient == null ? "role not settled" : pc.isDtlsClient ? "client" : "server"}${pc.isDtlsComplete ? ", handshake done" : ""}`],
  ];
}

function dataStateHtml(x) {
  const pc = latest(x)?.peerConnection;
  if (!pc) return `<p class="none">No peer connection.</p>`;
  const b = x.browser;
  const channelsText = (list, text) => (list?.length ? list.map((c) => `<span class="fmt">${esc(text(c))}</span>`).join("") : "none");
  const both = b ? sidesHtml(b, [
    ["SCTP", esc(pc.sctpState ?? "none"), esc(b.sctp?.state ?? "none")],
    ["Largest message", esc(pc.sctpMaxMessageSize ?? null) || null, esc(b.sctp?.maxMessageSize ?? null) || null],
    ["Data channels", channelsText(pc.dataChannels, (c) => `${c.label || "(no label)"}, id ${c.id ?? "not yet"}, ${c.state}`),
      channelsText(b.channels, (c) => `${c.label || "(no label)"}, id ${c.id ?? "not yet"}, ${c.state}`)],
    ...connectionRows(pc, b),
  ]) : "";
  return both + kv([
    ["SCTP"],
    ["State", esc(pc.sctpState ?? "none")],
    ["Largest message", esc(pc.sctpMaxMessageSize ?? "unknown")],
    ["Data channels"],
    ...(pc.dataChannels?.length ? pc.dataChannels.map((c) => [c.label || "(no label)",
      esc([`id ${c.id ?? "not yet"}`, c.state, c.ordered ? "ordered" : "unordered", c.maxRetransmits != null ? `${c.maxRetransmits} retransmits` : null,
        c.maxPacketLifeTime != null ? `${c.maxPacketLifeTime} ms life` : null, c.protocol ? `protocol ${c.protocol}` : null, c.negotiated ? "negotiated" : null].filter(Boolean).join(", "))])
      : [["Channels", "none"]]),
    ["Session"],
    ...pcRows(pc),
  ]);
}

function sdpSide(model, pack, index, title) {
  if (!pack) return `<div class="sdp"><div class="sdp-h"><b>${esc(title)}</b></div><p class="none">None in this exchange.</p></div>`;
  const d = pack.description;
  const cur = sections(pack.sdp), prev = pack.prev ? sections(pack.prev) : null;
  const m = index != null ? cur.media[index] : null;
  const others = cur.media.length - (m ? 1 : 0);
  const head = `<div class="sdp-h"><b>${esc(d.isLocal ? "Our" : "Their")} ${esc(d.type)}</b><span class="sub">${esc(d.label ?? "")} · #${esc(d.sequence)} · ${esc(d.result)}</span></div>`;
  const media = m
    ? `<pre>${sdpHtml(m, prev?.media[index] ?? null)}</pre>`
    : `<p class="none">${index == null ? "This stream has no m-line in this exchange." : `No m-line ${index} in it.`}</p>`;
  // With none of its own, the stream's view of the SDP is all of it.
  const rest = others ? (m ? `The other ${others} m-line${others === 1 ? "" : "s"}` : `Its ${others} m-line${others === 1 ? "" : "s"}`) : "";
  return `<div class="sdp">${head}${media}`
    + `<details${m ? "" : " open"}><summary>Session lines${prev ? ", against the previous" : ""}</summary><pre>${sdpHtml(cur.session, prev?.session ?? null)}</pre></details>`
    + (others ? `<details${m ? "" : " open"}><summary>${rest}</summary><pre>${sdpHtml(cur.media.filter((_, i) => i !== index).join("\r\n"), null)}</pre></details>` : "")
    + `</div>`;
}

function sdpTabHtml(x, row) {
  const pair = sdpPair(model, x);
  const index = mLineOf(x, row);
  return `<div class="sdp2">${sdpSide(model, pair.offer, index, "Offer")}${sdpSide(model, pair.answer, index, "Answer")}</div>`
    + `<p class="note">This stream's m-line${index != null ? ` (${index})` : ""}, each side against that side's previous SDP: tinted lines are new or changed, struck ones gone. `
    + `${model.header.redacted ? "Redacted: addresses, ICE credentials, fingerprints, keys and CNAMEs are stand-ins, the same one each time." : ""}</p>`;
}

function decisionHtml(x, row) {
  if (row.key === DATA_KEY) return `<p class="none">The library records decisions for RTP m-lines; the data channels' state is under State.</p>`;
  const d = decisionOf(x, row);
  if (!d) {
    const theirs = x.descriptions.some((e) => !e.isLocal);
    return `<p class="none">${theirs
      ? `Their ${esc(x.descriptions.find((e) => !e.isLocal).type)} has no m-line for ${esc(row.kind)} ${row.index}.`
      : "No decision: the library records one for each m-line of the far end's descriptions, and this exchange has none of theirs."}</p>`;
  }
  const desc = d.description;
  const crypto = d.crypto;
  return kv([
    ["The description"],
    ["What", `their ${esc(desc.type)}, #${esc(desc.sequence)}: ${esc(desc.result)}`],
    ["Why", desc.failureReason ? esc(desc.failureReason) : null],
    ["Left out", desc.omitted?.length ? desc.omitted.map((o) => `${esc(o.kind)} ${esc(o.streamIndex)}`).join(", ") : null],
    ["This m-line"],
    ["Outcome", esc(d.outcome) + (d.rejectReason ? `: ${esc(d.rejectReason)}` : "")],
    ["m-line", `${esc(d.mLineIndex)}${d.mid != null ? `, mid ${esc(d.mid)}` : ""}`],
    ["New stream", d.isNewStream ? `yes${d.createsPlaceholderTrack ? ", and a placeholder track for it" : ""}` : "no"],
    ["Directions", `ours ${esc(d.localStatus)}${d.localStatusBeforeAnswer ? ` (offered as ${esc(d.localStatusBeforeAnswer)})` : ""}, theirs ${esc(d.remoteStatus)}`],
    ["Formats", d.localFormats?.length ? d.localFormats.map((f) => formatHtml(f, true)).join("") : "none in common"],
    ["Their order", list(d.remotePayloadTypes?.map(String))],
    ["Telephone events", d.telephoneEventPayloadType != null ? `payload type ${esc(d.telephoneEventPayloadType)}${d.offeredTelephoneEventPayloadType ? `, theirs ${esc(d.offeredTelephoneEventPayloadType)}` : ""}` : "none"],
    ["FEC", d.fec ? `RED ${esc(d.fec.redPayloadType)}, ULPFEC ${esc(d.fec.ulpfecPayloadType)}` : null],
    ["SDES", crypto ? esc([crypto.outcome, crypto.cryptoSuite, crypto.usesSecureProfile ? "secure profile" : "plain profile",
      crypto.takesRemoteKeys ? "takes their keys" : null, crypto.keysComplete === false ? "keys incomplete" : null].filter(Boolean).join(", ")) : null],
    ["Closes RTCP", d.closesRtcp ? "yes" : null],
    ["Media to", d.destination ? esc(d.destination) : null],
    ["RTCP to", d.controlDestination ? esc(d.controlDestination) : null],
  ]) + `<p class="note">From the library's record of their description (SdpDescriptionRecord), not from reading the SDP.</p>`;
}

const EXT_NAMES = {
  "urn:ietf:params:rtp-hdrext:ssrc-audio-level": "audio level",
  "http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time": "abs-send-time",
  "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01": "transport-wide CC",
  "urn:ietf:params:rtp-hdrext:sdes:mid": "MID",
  "urn:ietf:params:rtp-hdrext:sdes:rtp-stream-id": "RID",
  "urn:ietf:params:rtp-hdrext:sdes:repaired-rtp-stream-id": "repaired RID",
  "http://www.webrtc.org/experiments/rtp-hdrext/abs-capture-time": "abs-capture-time",
  "urn:3gpp:video-orientation": "video orientation",
  "urn:ietf:params:rtp-hdrext:toffset": "toffset",
  "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay": "playout delay",
};

function extensionsHtml(x, row) {
  if (row.key === DATA_KEY) return `<p class="none">An m=application line has no RTP header extensions.</p>`;
  const pair = sdpPair(model, x);
  const index = mLineOf(x, row);
  const section = (pack) => (pack && index != null ? sections(pack.sdp).media[index] : null);
  const offered = extmapsOf(section(pair.offer)), answered = extmapsOf(section(pair.answer));
  const s = streamIn(x.snapshot, row);
  const ours = new Map((s?.headerExtensions ?? []).map((e) => [e.uri, e]));
  const t = transceiverOf(x.browser, row);
  const sends = new Map((t?.sendExtensions ?? []).map((e) => [e.uri, e.id])), reads = new Map((t?.receiveExtensions ?? []).map((e) => [e.uri, e.id]));
  const uris = [...new Set([...Object.keys(offered), ...Object.keys(answered), ...ours.keys(), ...sends.keys(), ...reads.keys()])];
  if (!uris.length && !s?.unknownRemoteExtmaps?.length) return `<p class="none">No header extensions on this m-line.</p>`;
  const offerBy = x.by === "us" ? "our" : "their", answerBy = x.by === "us" ? "their" : "our";
  const rows = uris.map((uri) => {
    const e = ours.get(uri);
    return `<tr><th scope="row"><b>${esc(EXT_NAMES[uri] ?? "")}</b><span class="sub mono">${esc(uri)}</span></th>`
      + `<td class="mono">${esc(offered[uri] ?? "–")}</td><td class="mono">${esc(answered[uri] ?? "–")}</td>`
      + `<td>${e ? (e.sendId != null ? `with ID ${esc(e.sendId)}${e.isSentNow ? "" : ", not now"}` : "no") : "–"}</td>`
      + `<td>${e?.remoteId != null ? `with ID ${esc(e.remoteId)}` : "–"}</td>`
      + (t ? `<td>${t.sendExtensions ? sends.has(uri) ? `with ID ${esc(sends.get(uri))}` : "no" : "doesn't say"}</td>`
        + `<td>${t.receiveExtensions ? reads.has(uri) ? `with ID ${esc(reads.get(uri))}` : "no" : "doesn't say"}</td>` : "") + `</tr>`;
  }).join("");
  return `<div class="scroll"><table class="t"><thead><tr><th scope="col">Extension</th><th scope="col">ID in ${offerBy} offer</th>`
    + `<th scope="col">ID in ${answerBy} answer</th><th scope="col">We send it</th><th scope="col">We read it</th>${t ? `<th scope="col">${esc(x.browser.browser)} sends it</th><th scope="col">${esc(x.browser.browser)} reads it</th>` : ""}</tr></thead><tbody>${rows}</tbody></table></div>`
    + (s?.unknownRemoteExtmaps?.length ? `<p class="note">In their SDP, and unknown to the library: <span class="mono">${s.unknownRemoteExtmaps.map(esc).join(", ")}</span>.</p>` : "")
    + `<p class="note">"We send it" and "We read it" are the library's, after the exchange; the IDs are each SDP's.${t ? ` ${esc(x.browser.browser)}'s are from its sender's and receiver's getParameters().` : ""}</p>`;
}

// ---- Events ----

document.addEventListener("click", (event) => {
  const target = event.target.closest("[data-n], [data-tab]");
  if (!target || !model) return;
  if (target.dataset.tab) { tab = target.dataset.tab; renderDetail(); $(`tab-${tab}`)?.focus(); return; }
  pickedN = Number(target.dataset.n);
  if (target.dataset.row) pickedRow = target.dataset.row;
  const focus = target.dataset.row ? `.cell[data-n="${pickedN}"][data-row="${CSS.escape(pickedRow)}"]` : `.xch[data-n="${pickedN}"]`;
  render();
  document.querySelector(focus)?.focus();
});

document.addEventListener("keydown", (event) => {
  const tabEl = event.target.closest?.(".tab");
  if (!tabEl || (event.key !== "ArrowRight" && event.key !== "ArrowLeft")) return;
  const i = TABS.findIndex(([id]) => id === tab);
  tab = TABS[(i + (event.key === "ArrowRight" ? 1 : TABS.length - 1)) % TABS.length][0];
  renderDetail();
  $(`tab-${tab}`)?.focus();
});

$("open-file").addEventListener("change", (event) => openFile(event.target.files?.[0]));
document.addEventListener("dragover", (event) => { if (live) return; event.preventDefault(); document.body.classList.add("dragging"); });
document.addEventListener("dragleave", (event) => { if (!event.relatedTarget) document.body.classList.remove("dragging"); });
document.addEventListener("drop", (event) => {
  if (live) return;
  event.preventDefault();
  document.body.classList.remove("dragging");
  openFile(event.dataTransfer?.files?.[0]);
});

if (!(await loadLab())) loadServed();
