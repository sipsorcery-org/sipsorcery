// The inspector's four lanes, drawn: lanes.js has what's shown and what each button does. The trace comes from the CLI
// that serves the page (trace.jsonl), or a file the user opens or drops; or, from sdp lab, as it's written, with the
// lab's controls (lab.js). Two SDPs that weren't exchanged go to the CLI (negotiate), for what SIPSorcery makes of them.

import { connectLab, renderLab, wireLab } from "./lab.js";
import { parseTrace } from "./model.js";
import {
  answered, apply, cardsOf, chooseNotes, edit, firstState, follow, goTo, linesOf, linkOf, linksOf, markOf, move, nowOf, pendingOf,
  pick, problemsOf, readTrace, reset, SIDES, summaryOf, timelineOf, toggleExplain, toggleLink, togetherOf, type, wayOf,
} from "./lanes.js";

const $ = (id) => document.getElementById(id);
const esc = (t) => String(t ?? "").replace(/[&<>"]/g, (ch) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[ch]));
const Our = { ours: "Our", theirs: "Their" }, our = { ours: "our", theirs: "their" };

let model = null, state = null;
let live = null;        // sdp lab: { state }, while the page is a lab's
let trace = null;       // sdp lab: the trace so far, read, and its header's line
let saveUrl = null;

// ---- The page's parts ----

const TICK = `<svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true"><path d="M2.5 8.5 L6.5 12.5 L13.5 4" fill="none" stroke="currentColor" stroke-width="2.4"/></svg>`;
const CROSS = `<svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true"><path d="M3 3 L13 13 M13 3 L3 13" fill="none" stroke="currentColor" stroke-width="2.4"/></svg>`;
const WARN = `<svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true"><path d="M8 2 L15 14 H1 Z M8 6.5 V10 M8 11.2 V12.8" fill="none" stroke="currentColor" stroke-width="1.6"/></svg>`;
const CHAIN = `<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" aria-hidden="true"><path d="M10 14 a4.5 4.5 0 0 0 6.6 .4 l3-3 a4.5 4.5 0 0 0 -6.4 -6.4 l-1.6 1.6"/><path d="M14 10 a4.5 4.5 0 0 0 -6.6 -.4 l-3 3 a4.5 4.5 0 0 0 6.4 6.4 l1.6 -1.6"/></svg>`;
const chevron = (d) => `<svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true"><path d="${d}" fill="none" stroke="currentColor" stroke-width="2.5"/></svg>`;

const titleHtml = (side) => `<div class="title" id="${side}-title"><h2>${Our[side]} SDP</h2><span class="mark" id="${side}-mark"></span><span class="title-buttons" id="${side}-buttons"></span></div>`;

const laneHtml = (side) => `<section class="lane ${side}" id="${side}-lane" aria-label="${Our[side]} SDP"><div class="ways" id="${side}-ways" role="group" aria-label="How to explain ${our[side]} SDP" hidden></div>`
  + `<div class="sdp-lane mono" id="${side}-sdp"><div class="sdp-in"><div id="${side}-lines"></div>`
  + `<textarea id="${side}-text" data-side="${side}" aria-label="${Our[side]} SDP" spellcheck="false" autocomplete="off" wrap="soft" readonly></textarea></div></div>`
  + `<div class="words" id="${side}-words" tabindex="0" role="region" aria-label="${Our[side]} SDP explained" hidden></div></section>`;

const cardsPartHtml = (side) => `<div class="cards" id="${side}-cards"></div>`;

const timelinePartHtml = (side) => `<div class="timeline ${side}" id="${side}-timeline" role="group" aria-label="${Our[side]} SDPs"></div>`;

$("lanes").innerHTML = titleHtml("ours") + `<h2 class="head">Our streams</h2><div class="head" id="both"></div><h2 class="head">Their streams</h2>` + titleHtml("theirs")
  + laneHtml("ours") + cardsPartHtml("ours") + `<div class="arrows" id="arrows"></div>` + cardsPartHtml("theirs") + laneHtml("theirs")
  + `<div class="together" id="together" tabindex="0" role="region" aria-label="Both SDPs explained" hidden></div><div class="box" id="box" role="status"></div>`
  + timelinePartHtml("ours") + `<div class="link" id="link"></div>` + timelinePartHtml("theirs");

// Draws only what's changed, and leaves the focus on the button that had it, if there's still one that does the same.
const drawn = new Map();
function setHtml(id, html) {
  if (drawn.get(id) === html) return;
  drawn.set(id, html);
  const el = $(id), key = el.contains(document.activeElement) ? document.activeElement.dataset.key : null;
  el.innerHTML = html;
  if (key) el.querySelector(`[data-key="${CSS.escape(key)}"]`)?.focus({ preventScroll: true });
}

// A button: what it does, on which side, and with what. Click has the rest.
const button = (does, side, text, { cls = "btn", n = "", label = "", attrs = "" } = {}) => `<button type="button" class="${cls}" data-do="${does}" data-side="${side}" data-n="${n}"`
  + ` data-key="${does === "reset" ? "edit" : does}-${side}-${n}"${label ? ` aria-label="${esc(label)}"` : ""}${attrs ? ` ${attrs}` : ""}>${text}</button>`;

// ---- Drawing ----

function render() {
  for (const side of SIDES) {
    drawTitle(side);
    drawLane(side);
    drawTimeline(side);
    setHtml(`${side}-cards`, cardsOf(model, state, side).map((c, i) => cardHtml(c, i, side)).join(""));
  }
  drawArrows();
  drawTogether();
  drawBox();
  const link = linkOf(state);
  setHtml("link", button("link", "", `${CHAIN}<span>${link.on ? "Linked" : "Link"}</span>`, { cls: `link-btn${link.on ? " on" : ""}`, attrs: `aria-pressed="${link.on}"${link.resting ? " disabled" : ""}` }));
}

function drawTitle(side) {
  const mark = markOf(model, state, side), editing = state.edits[side] !== null, open = state.explain[side];
  setHtml(`${side}-mark`, !mark ? "" : mark.state === "fine" ? `${TICK}<span>Valid</span>`
    : button("line", side, `${mark.state === "bad" ? CROSS : ""}<span>${esc(mark.text)}</span>`, { cls: `mark-btn ${mark.state}`, n: mark.line }));
  setHtml(`${side}-buttons`, !mark ? "" : button("explain", side, open ? "Close" : "Explain", { label: `${open ? "Close the explanation of" : "Explain"} ${our[side]} SDP`, attrs: `aria-expanded="${open}"` })
    + (editing ? button("reset", side, "Reset", { cls: "btn on", label: `Reset ${our[side]} SDP` }) : button("edit", side, "Edit", { label: `Edit ${our[side]} SDP` })));
}

const changedClass = (l) => (l.error === "bad" ? " bad" : l.changed ? ` ${l.changed}` : l.head ? " m" : "");

function drawLane(side) {
  const way = wayOf(state, side), text = $(`${side}-text`), editing = state.edits[side] !== null, { text: sdp } = nowOf(model, state, side);
  $(`${side}-lane`).classList.toggle("editing", editing);
  $(`${side}-lane`).classList.toggle("explained", way !== null);
  $(`${side}-ways`).hidden = way === null;
  if (way) setHtml(`${side}-ways`, button("summary", side, "Summary", { attrs: `aria-pressed="${way === "summary"}"` }) + button("notes", side, "With the SDP", { attrs: `aria-pressed="${way === "notes"}"` }));

  $(`${side}-sdp`).hidden = way === "summary";
  $(`${side}-words`).hidden = way !== "summary";
  if (way === "summary") {
    const words = summaryOf(model, state, side);
    setHtml(`${side}-words`, `<p class="words-head">${esc(words.head)}</p>` + words.sections.map((x) => sectionHtml(x, x.rows.map((f) => `<div class="fact"><span class="topic">${esc(f.topic)}</span>${factHtml(f.text, f.changed)}</div>`).join(""))).join(""));
  } else {
    setHtml(`${side}-lines`, state[side] ? linesOf(model, state, side).map(lineHtml).join("") : `<div class="none-yet">No SDP yet</div>`);
  }

  // The box over the lines: there to select and copy from until it's being edited.
  text.hidden = !state[side] || way !== null;
  text.readOnly = !editing;
  text.tabIndex = editing ? 0 : -1;
  $(`${side}-sdp`).tabIndex = editing ? -1 : 0;
  if (text.value !== sdp) text.value = sdp;
}

const lineHtml = (l) => l.notes.map((q) => `<div class="note-line k-${l.key}${q.changed ? " strong" : ""}"><b>${esc(q.topic)}</b>${esc(q.text)}</div>`).join("")
  + `<div class="line k-${l.key}${changedClass(l)}${l.dim ? " dim" : ""}${l.error === "ignored" ? " ignored" : ""}" data-line="${l.n}"${l.goto ? " data-goto" : ""}><span class="n${l.error ? ` ${l.error}` : ""}" aria-hidden="true">${l.n}</span>${esc(l.text)}</div>`;

const factHtml = (text, changed) => `<span><span class="says${changed ? " strong" : ""}">${esc(text)}</span></span>`;
const sectionHtml = (x, rows) => `<section class="words-section k-${x.key}"><h3>${esc(x.title)}</h3>${rows}</section>`;

function cardHtml(c, i, side) {
  if (!c) return `<div class="card-gap">${state[side] ? "Not in this SDP" : "No SDP yet"}</div>`;
  return button("pick", side, `<span class="card-name">${esc(c.name)}</span><span class="card-dir mono${c.turned ? " strong" : ""}">${esc(c.dir)}</span><span class="card-codecs">${esc(c.codecs)}</span>`,
    { cls: `stream-card k-${c.key}${c.open ? "" : " shut"}`, n: i + 1, attrs: `aria-pressed="${c.picked}"` });
}

function drawArrows() {
  const pending = pendingOf(model, state);
  setHtml("arrows", linksOf(model, state).map((k) => `<div class="arrow${k ? ` k-${k.key}` : ""}">${k ? arrowHtml(k) : ""}</div>`).join("")
    + (pending ? `<div class="pending">${pending.canApply ? button("apply", "", "Apply", { cls: "apply" }) : ""}<p>${esc(pending.text)}</p></div>` : ""));
}

// Half of an arrow that shows its packets: solid while they're going, hollow while there are none, and red while they
// weren't agreed or are no use. Alone, it's the whole arrow; a red half stands apart from one that isn't.
function halfHtml(half, seen, alone, apart) {
  if (!seen) return "";
  const x = (n) => (half === "left" ? n : 140 - n), end = alone ? (seen === "hollow" ? 135 : 136) : apart ? 68 : 70.5;
  return seen === "hollow"
    ? `<path class="hollow" d="M${x(end)} 12 H${x(20)} V5 L${x(4.5)} 15 L${x(20)} 25 V18 H${x(end)}${alone ? " Z" : ""}"/>`
    : `<path class="${seen}" d="M${x(2)} 15 L${x(20)} 3 V12.5 H${x(end)} V17.5 H${x(20)} V27 Z"/>`;
}

const packetsHtml = (k) => {
  const { left, right } = k.packets, alone = !left || !right, apart = (left === "wrong") !== (right === "wrong");
  return `<svg class="packets" width="140" height="30" viewBox="0 0 140 30" role="img" aria-label="${esc(k.says)}">${halfHtml("left", left, alone, apart)}${halfHtml("right", right, alone, apart)}</svg>`;
};

const arrowHtml = (k) => (k.packets ? packetsHtml(k) : k.left || k.right
  ? `<svg width="140" height="30" viewBox="0 0 140 30" role="img" aria-label="${esc(k.says)}"><path d="M${k.left ? 16 : 4} 15 H${k.right ? 124 : 136}" stroke="currentColor" stroke-width="5"/>`
    + (k.left ? `<path d="M2 15 L20 3 L20 27 Z" fill="currentColor"/>` : "") + (k.right ? `<path d="M138 15 L120 3 L120 27 Z" fill="currentColor"/>` : "") + `</svg>`
  : `<svg class="none" width="140" height="30" viewBox="0 0 140 30" role="img" aria-label="${esc(k.says)}"><path d="M6 15 H54 M86 15 H134" stroke="currentColor" stroke-width="3" stroke-dasharray="5 5"/><path d="M62 7 L78 23 M78 7 L62 23" stroke="currentColor" stroke-width="3"/></svg>`)
  + `<span class="arrow-label">${esc(k.label)}</span>` + (k.note ? `<span class="arrow-note${k.wrong ? " wrong" : ""}">${esc(k.note)}</span>` : "");

function drawTogether() {
  const can = SIDES.every((side) => state[side] > 0), on = can && state.explain.both;
  setHtml("both", can ? button("explain", "both", on ? "Close" : "Explain both", { attrs: `aria-expanded="${on}"` }) : "");
  $("together").hidden = !on;
  if (!on) return;
  const x = togetherOf(model, state);
  setHtml("together", `<div class="pair pair-head"><span></span><b>${esc(x.ours)}</b><b>${esc(x.theirs)}</b></div>`
    + x.sections.map((part) => sectionHtml(part, part.rows.map((f) => `<div class="pair"><span class="topic">${esc(f.topic)}</span>`
      + (f.alike ? `<span class="alike"><span class="says${f.changed.ours || f.changed.theirs ? " strong" : ""}">Both: ${esc(f.both)}</span></span>`
        : SIDES.map((side) => `<b>${factHtml(f[side], f.changed[side])}</b>`).join("")) + `</div>`).join(""))).join(""));
}

function drawBox() {
  const x = problemsOf(model, state);
  $("box").className = `box ${x.state}`;
  setHtml("box", `<p class="box-title">${x.state === "fine" ? TICK : x.state === "bad" ? CROSS : x.state === "odd" ? WARN : ""}<span>${esc(x.title)}</span></p>` + x.items.map((i) => `<p>${esc(i)}</p>`).join(""));
}

function drawTimeline(side) {
  const x = timelineOf(model, state, side), off = (on) => (on ? "disabled" : "");
  setHtml(`${side}-timeline`, `<div class="steps-row${x.locked ? " locked" : ""}">` + button("back", side, chevron("M13 3 L6 10 L13 17"), { cls: "chevron", label: `${Our[side]} previous SDP`, attrs: off(x.first) })
    + `<div class="steps" id="${side}-steps">` + x.steps.map((s) => button("go", side, `<span class="dot-n">${s.n}</span><span class="dot-type">${esc(s.type)}</span>`,
      { cls: `step${s.reached ? " reached" : ""}${s.current ? " current" : ""}`, n: s.n, label: s.says, attrs: `${s.current ? `aria-current="step" ` : ""}${off(x.locked)}` })).join("") + `</div>`
    + button("next", side, chevron("M7 3 L14 10 L7 17"), { cls: "chevron", label: `${Our[side]} next SDP`, attrs: off(x.last) }) + `</div>` + (x.locked ? `<p class="lock-note">${esc(x.locked)}</p>` : ""));

  // A long timeline scrolls: the SDP it's at stays in view.
  const steps = $(`${side}-steps`), at = steps?.querySelector(".current");
  if (at) steps.scrollLeft = at.offsetLeft - (steps.clientWidth - at.offsetWidth) / 2;
}

// ---- Changes ----

// The state after something's done, drawn. An SDP that's been stepped, picked or explained goes to what changed in it,
// at once, as a long scroll is a second of moving text. One that's being typed in stays where it is.
function set(next) {
  const was = state;
  state = next;
  render();
  for (const side of SIDES) {
    if (was?.[side] !== state[side] || was.picked !== state.picked || was.explain[side] !== state.explain[side] || was.notes[side] !== state.notes[side]) show(side);
  }
}

function show(side) {
  const lane = $(`${side}-sdp`), line = lane.querySelector("[data-goto]");
  lane.scrollTop = line ? Math.max(0, line.offsetTop - 112) : 0;
  $(`${side}-words`).scrollTop = 0;
}

// Goes to a line of a side's SDP (from 0), with the cursor at its end if it's being edited.
function jump(side, line, stay) {
  if (state.explain[side]) set(toggleExplain(state, side));
  const lane = $(`${side}-sdp`), row = lane.querySelector(`[data-line="${line + 1}"]`), text = $(`${side}-text`);
  if (!row) return;
  const top = stay ? lane.scrollTop : Math.max(0, row.offsetTop - 112);
  if (state.edits[side] !== null) {
    const end = text.value.split("\n").slice(0, line + 1).join("\n").length;
    text.focus({ preventScroll: true });
    text.setSelectionRange(end, end);
  }
  lane.scrollTop = top;
}

// Ready to type, with the cursor at the end of the first line that can be seen and nothing moved.
function beginEdit(side) {
  set(edit(model, state, side));
  const lane = $(`${side}-sdp`), rows = [...lane.querySelectorAll("[data-line]")];
  jump(side, Math.max(0, rows.findIndex((x) => x.offsetTop + 8 >= lane.scrollTop)), true);
}

async function doApply() {
  const { state: next, ask } = apply(model, state);
  set(next);
  if (ask) set(answered(model, state, next.asking, await askSipsorcery(ask)));
}

async function askSipsorcery(ask) {
  try {
    const response = await fetch("negotiate", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(ask) });
    return await response.json();
  } catch {
    return { error: "The command that serves this page isn’t answering. Is it still running?" };
  }
}

const DOES = {
  back: (side) => set(move(model, state, side, -1)),
  next: (side) => set(move(model, state, side, 1)),
  go: (side, n) => set(goTo(model, state, side, n)),
  link: () => set(toggleLink(model, state)),
  edit: (side) => beginEdit(side),
  reset: (side) => { set(reset(model, state, side)); show(side); },
  line: (side, n) => jump(side, n),
  pick: (side, n) => set(pick(state, n)),
  explain: (side) => set(toggleExplain(state, side)),
  summary: (side) => set(chooseNotes(state, side, false)),
  notes: (side) => set(chooseNotes(state, side, true)),
  apply: () => doApply(),
};

$("lanes").addEventListener("click", (event) => {
  const target = event.target.closest("[data-do]");
  if (target && model) DOES[target.dataset.do](target.dataset.side, Number(target.dataset.n));
});

$("lanes").addEventListener("input", (event) => {
  const side = event.target.dataset?.side;
  if (side && event.target.tagName === "TEXTAREA") set(type(state, side, event.target.value));
});

// ---- Loading ----

function banner(text, error = false) {
  const b = $("banner");
  b.hidden = !text;
  b.textContent = text ?? "";
  b.classList.toggle("error", error);
}

function showLanes(title) {
  $("empty").hidden = true;
  $("lanes").hidden = false;
  $("who").textContent = `SIPSorcery and ${model.name}`;
  document.title = title;
}

function showTrace(text, name, served) {
  const read = parseTrace(text);
  if (read.error) {
    banner(`${name} isn't a trace this page reads. ${read.error}`, true);
    $("empty").hidden = !!model;
    return;
  }
  model = readTrace(read);
  state = null;
  banner(read.header.redacted ? null : `${name} isn't redacted: it has the addresses, ICE credentials and keys it was written with.`);
  if (saveUrl) URL.revokeObjectURL(saveUrl);
  saveUrl = URL.createObjectURL(new Blob([text], { type: "application/jsonl" }));
  Object.assign($("save"), { href: saveUrl, download: name, hidden: false });
  $("details").hidden = !served;      // it has the trace that's served, and not one opened here
  showLanes(`SDP inspector · ${name}`);
  set(firstState(model, false));
}

async function loadServed() {
  try {
    const response = await fetch("trace.jsonl", { cache: "no-store" });
    if (!response.ok) throw new Error(String(response.status));
    showTrace(await response.text(), /filename="([^"]+)"/.exec(response.headers.get("Content-Disposition") ?? "")?.[1] ?? "trace.jsonl", true);
  } catch {
    $("empty").hidden = false;
  }
}

function openFile(file) {
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => showTrace(String(reader.result), file.name, false);
  reader.readAsText(file);
}

$("open-file").addEventListener("change", (event) => openFile(event.target.files?.[0]));
document.addEventListener("dragover", (event) => { if (live) return; event.preventDefault(); document.body.classList.add("dragging"); });
document.addEventListener("dragleave", (event) => { if (!event.relatedTarget) document.body.classList.remove("dragging"); });
document.addEventListener("drop", (event) => {
  if (live) return;
  event.preventDefault();
  document.body.classList.remove("dragging");
  openFile(event.dataTransfer?.files?.[0]);
});

// ---- sdp lab ----

let first = null;       // the lab's state before the page is live
let wants = true;       // whether the lab's controls are wanted

function drawLab() {
  $("lab").hidden = !wants;
  $("controls").textContent = wants ? "Hide controls" : "Controls";
  $("controls").setAttribute("aria-expanded", String(wants));
  renderLab($("lab"), live.state);
}

async function loadLab() {
  const lab = await connectLab({
    lines: showLive,
    state: (x) => { if (live) { live.state = x; drawLab(); } else first = x; },
    status: (text) => banner(text, !!text),
  });
  if (!lab) return false;
  live = { state: first };
  $("open-label").hidden = true;
  $("controls").hidden = false;
  $("details").hidden = false;
  Object.assign($("save"), { href: "trace.jsonl", hidden: false });
  drawLab();
  wireLab($("lab"), lab, () => live.state, (x) => { live.state = x; drawLab(); });
  $("controls").addEventListener("click", () => { wants = !wants; drawLab(); });
  return true;
}

// More of the trace: only what's new is read, as a browser's report comes every few seconds for as long as the lab runs.
function showLive(lines) {
  const headerLine = trace?.headerLine ?? lines[0], more = parseTrace([headerLine, ...(trace ? lines : lines.slice(1))].join("\n"));
  if (more.error) return;
  trace = { headerLine, header: more.header, events: [...(trace?.events ?? []), ...more.events] };
  const was = model;
  model = readTrace(trace);
  $("save").download = trace.header.ours?.mode ? `sdp-lab-${trace.header.ours.mode}.jsonl` : "sdp-lab.jsonl";
  showLanes(`SDP lab · ${model.name}`);
  set(state ? follow(was, model, state) : firstState(model, true));
}

if (!(await loadLab())) loadServed();
