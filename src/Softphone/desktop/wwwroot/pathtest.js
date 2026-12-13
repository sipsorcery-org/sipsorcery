// Connection tests (docs/bandwidth-test.md): a test call's panel on the stage, where the call's
// video would be. While the test runs: "Testing the connection to Bob", the phases as steps, and a
// chart per direction, live: what was sent and what arrived (kbit/s, as lines), and the standing
// queue under it (ms, a chart of its own: two measures, two charts). At the end, the summary card:
// the two directions as columns, as Call quality's ↑ Sent and ↓ Received are, with Copy summary,
// Test again and Test through the relay. The host (Phone.cs, PathTestRunner.cs) runs the test and
// sends "pathtest" (four times a second, with the 100 ms windows since the last), "pathtest-result"
// (the summary) and "pathtest-note" (their phone can't do tests).
//
// Each end sees the same, from its own side: ↑ is always this end's sending direction.

import { $, ICON, escHtml as esc, log, post, shortName } from "./util.js";

// Per call: the test's number (Test again makes the next), its phase and modes, and the windows
// each way, by window number (100 ms of the sender's own clock each).
const tests = new Map();
// A note per call, until it ends: "Bob's phone can't do connection tests: this is an ordinary call now".
const notes = new Map();
const WINDOW_S = 0.1;

function testFor(id, number) {
  let t = tests.get(id);
  if (!t || (number && t.number !== number)) {
    t = { number: number ?? 1, phase: 0, upMode: "rest", upKbps: 0, downMode: "rest", rtt: null, up: [], down: [], result: null };
    tests.set(id, t);
  }
  return t;
}

/** "pathtest": the test as it goes. */
export function onPathTest(msg) {
  const t = testFor(msg.id, msg.number);
  t.phase = msg.phase;
  t.upMode = msg.upMode;
  t.upKbps = msg.upKbps;
  t.downMode = msg.downMode;
  t.rtt = msg.rttMs;
  for (const w of msg.up ?? []) t.up.push(w);
  for (const w of msg.down ?? []) t.down.push(w);
  scheduleDraw();
}

/** "pathtest-result": the summary, for the card. */
export function onPathTestResult(msg) {
  const t = testFor(msg.id, msg.number);
  t.result = msg.summary;
  t.phase = 4;
  log(`call ${msg.id}: connection test ${t.number} done: ${msg.summary?.short ?? ""}`);
}

/** "pathtest-note": something to say about a test call (their phone can't do tests). */
export function onPathTestNote(msg) {
  notes.set(msg.id, msg.text);
  log(`call ${msg.id}: ${msg.text}`);
}

/** A test call's note, while the call lasts. */
export const pathTestNote = (id) => notes.get(id) ?? null;

/** The call's gone: its test with it. */
export function forgetPathTest(id) {
  tests.delete(id);
  notes.delete(id);
}

// ---- The panel ----

let shownId = null;
let them = "them";
let drawPending = false;

function scheduleDraw() {
  if (drawPending) return;
  drawPending = true;
  requestAnimationFrame(() => { drawPending = false; drawCharts(); });
}

const fmtRate = (kbps) => kbps >= 1000 ? `${(kbps / 1000).toFixed(kbps >= 10000 ? 0 : 1)} Mbit/s` : `${Math.round(kbps)} kbit/s`;

/**
 * Draws the panel for the selected call, if it's a connected test call (e: the page's entry for
 * it, h its host state); hides it otherwise. Called from render().
 */
export function renderPathTest(e, shown) {
  const panel = $("pathTest");
  if (!shown || !e) { panel.hidden = true; shownId = null; return; }
  const h = e.h;
  const t = testFor(e.id, h.testCount || undefined);
  // The host's result survives a reload of the page; the windows don't.
  if (!t.result && h.pathResult && !h.testing) t.result = h.pathResult;
  them = shortName(h.remote);
  panel.hidden = false;
  if (shownId !== e.id) { shownId = e.id; panel.dataset.call = e.id; }
  const caller = !!h.outgoing;
  // Done once its result is in (the host's state may say it's still running a moment longer).
  const done = !!t.result;
  const running = !!h.testing && !done;
  $("ptTitle").textContent = done ? `Connection to ${them}` : running || h.testCount ? `Testing the connection to ${them}` : `Connecting to ${them}…`;
  $("ptSub").textContent = (h.testCount > 1 ? `Test ${h.testCount}` : "") + (h.testRelay ? `${h.testCount > 1 ? " · " : ""}through the relay` : "");
  $("ptSub").hidden = !$("ptSub").textContent;

  // The phases as steps: Getting ready · You → Bob · Bob → you · Both ways · Done. The caller sends first.
  const steps = ["Getting ready", caller ? `You → ${them}` : `${them} → you`, caller ? `${them} → you` : `You → ${them}`, "Both ways", "Done"];
  const phase = done ? 4 : t.phase;
  const ol = $("ptSteps");
  const html = steps.map((s, i) => `<li class="${i < phase ? "past" : i === phase ? "now" : ""}"${i === phase ? ' aria-current="step"' : ""}>${esc(s)}</li>`).join("");
  if (ol.dataset.html !== html) { ol.innerHTML = html; ol.dataset.html = html; }

  $("ptUpName").textContent = `↑ You → ${them}`;
  $("ptDownName").textContent = `↓ ${them} → you`;
  $("ptUpNow").textContent = nowText(t.up, running && phaseIsOurs(t.phase, caller, "up") ? t.upMode : null);
  $("ptDownNow").textContent = nowText(t.down, running && phaseIsOurs(t.phase, caller, "down") ? t.downMode : null);
  $("ptRtt").textContent = t.rtt != null && running ? `Round trip now: ${Math.round(t.rtt)} ms` : "";

  renderSummary(done ? t.result : null);

  // Buttons: Stop test while it runs; at the end Copy summary, Test again, and (WebRTC only, not
  // already through it) Test through the relay. End is on the control bar, as on any call.
  const acts = $("ptActions");
  const key = `${running}:${done}:${!!h.webRtc}:${!!h.testRelay}`;
  if (acts.dataset.key !== key) {
    acts.dataset.key = key;
    acts.replaceChildren();
    const btn = (cls, html, title, onclick) => {
      const b = Object.assign(document.createElement("button"), { type: "button", className: `btn am-small ${cls}`, title, onclick });
      b.innerHTML = html;
      acts.append(b);
      return b;
    };
    if (running) btn("", "Stop test", "Stop the test now: both ends get what's been measured", () => post({ type: "pathtest-stop", id: shownId }));
    if (done) {
      const copy = btn("", `${ICON.copy}<span>Copy summary</span>`, "The summary as text, to paste into a message or a bug report", () => {
        const r = tests.get(shownId)?.result;
        if (!r) return;
        post({ type: "copy", text: r.text });
        copy.querySelector("span").textContent = "Copied";
        setTimeout(() => { copy.querySelector("span").textContent = "Copy summary"; }, 2000);
      });
      btn("btn-primary", "Test again", `Test the connection to ${them} again, on this call`, () => post({ type: "pathtest-again", id: shownId }));
      if (h.webRtc && !h.testRelay)
        btn("", "Test through the relay", `Ends this call and places another test call to ${them}, with Always relay on for it alone`, () => post({ type: "pathtest-relay", id: shownId }));
    }
  }
  scheduleDraw();
}

// Whether the phase has this end's direction (up) or theirs (down) sending its load.
function phaseIsOurs(phase, caller, dir) {
  if (phase === 3) return true;
  if (phase !== 1 && phase !== 2) return false;
  const upNow = caller ? phase === 1 : phase === 2;
  return dir === "up" ? upNow : !upNow;
}

// "1.2 Mbit/s arriving · ramping up", from a direction's latest window while it's sending its
// load (mode); otherwise the most that arrived so far ("peak 4.5 Mbit/s"), or "Waiting…".
function nowText(windows, mode) {
  const w = windows[windows.length - 1];
  if (!w) return "Waiting…";
  if (!mode) {
    const peak = Math.max(...windows.map((x) => x.rxKbps));
    return peak > 0 ? `peak ${fmtRate(peak)}` : "Waiting…";
  }
  const what = { ramp: "ramping up", drain: "draining", hold: "holding", both: "both ways", done: "done", rest: "" }[mode ?? ""] ?? "";
  return `${fmtRate(w.rxKbps)} arriving${what ? ` · ${what}` : ""}`;
}

function renderSummary(r) {
  const box = $("ptSummary");
  box.hidden = !r;
  if (!r) { box.dataset.at = ""; return; }
  const key = `${r.at}:${r.short}`;
  if (box.dataset.at === key) return;
  box.dataset.at = key;
  const when = new Date(r.at);
  const head = `${when.toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" })} ${when.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })} · ${r.seconds} s`;
  const rows = [["Carries", "carries"], ["Peak delivered", "peak"], ["Queue", "queue"], ["Round trip", "roundTrip"], ["Lost", "lost"], ["Jitter", "jitter"], ["Good for", "goodFor"]];
  box.innerHTML = `
    <div class="pt-sum-head">${esc(head)}${r.light ? ' · <span class="pt-light" title="A metered network at one end: a lighter test, to 1.6 Mbit/s">light test</span>' : ""}</div>
    ${r.path ? `<div class="pt-sum-path">Path: ${esc(r.path)}</div>` : ""}
    <table class="pt-table">
      <thead><tr><th scope="col"></th><th scope="col">↑ You → ${esc(r.them)}</th><th scope="col">↓ ${esc(r.them)} → you</th></tr></thead>
      <tbody>${rows.map(([label, k]) => `<tr><th scope="row">${label}</th><td>${esc(r.up?.[k] ?? "")}</td><td>${esc(r.down?.[k] ?? "")}</td></tr>`).join("")}</tbody>
    </table>
    ${r.verdict ? `<p class="pt-verdict">${esc(r.verdict)}</p>` : ""}
    ${r.aborted && !r.verdict?.includes(r.aborted) ? `<p class="pt-aborted">Stopped early: ${esc(r.aborted)}.</p>` : ""}`;
}

// ---- The charts: per direction, the rate (sent and arrived) above, the queue below ----

const HOVER = { canvas: null, x: 0 };

function colors() {
  const cs = getComputedStyle($("pathTest"));
  const v = (n) => cs.getPropertyValue(n).trim();
  return { sent: v("--pt-sent"), arrived: v("--pt-arrived"), queue: v("--pt-queue"), grid: v("--border"), ink: v("--muted"), surface: v("--surface") };
}

function drawCharts() {
  if (!shownId || $("pathTest").hidden) return;
  const t = tests.get(shownId);
  if (!t) return;
  const c = colors();
  drawDir("ptUpRate", "ptUpQueue", t.up, c);
  drawDir("ptDownRate", "ptDownQueue", t.down, c);
}

// The canvas's drawing context at the device's pixel ratio, sized to the element.
function ctxFor(canvas) {
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight;
  if (!w || !h) return null;
  if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
    canvas.width = Math.round(w * dpr);
    canvas.height = Math.round(h * dpr);
  }
  const g = canvas.getContext("2d");
  g.setTransform(dpr, 0, 0, dpr, 0, 0);
  g.clearRect(0, 0, w, h);
  return { g, w, h };
}

// A tidy top for an axis: 1, 2 or 5 times a power of ten, at or above the value.
function niceMax(v) {
  if (v <= 0) return 1;
  const p = 10 ** Math.floor(Math.log10(v));
  for (const m of [1, 2, 5, 10]) if (m * p >= v) return m * p;
  return 10 * p;
}

const PAD = { l: 64, r: 8, t: 6, b: 18 };

function drawDir(rateId, queueId, windows, c) {
  const first = windows.length ? windows[0].n : 0;
  const last = windows.length ? windows[windows.length - 1].n : 0;
  // At least 10 s across, so the start of a test doesn't stretch a few windows over the width.
  const span = Math.max(100, last - first + 1);
  const xOf = (n, w) => PAD.l + ((n - first) / span) * (w - PAD.l - PAD.r);

  const rc = ctxFor($(rateId));
  if (rc) {
    const top = niceMax(Math.max(100, ...windows.map((x) => Math.max(x.sentKbps, x.rxKbps))) * 1.05);
    axes(rc, top, (v) => fmtRate(v), c, first, span);
    const yOf = (v) => PAD.t + (1 - v / top) * (rc.h - PAD.t - PAD.b);
    stepLine(rc.g, windows, (x) => xOf(x.n, rc.w), (x) => yOf(x.sentKbps), c.sent);
    stepLine(rc.g, windows, (x) => xOf(x.n, rc.w), (x) => yOf(x.rxKbps), c.arrived);
    hoverMark(rc, $(rateId), windows, (x) => xOf(x.n, rc.w), c);
  }
  const qc = ctxFor($(queueId));
  if (qc) {
    const top = niceMax(Math.max(50, ...windows.map((x) => x.queueMs)) * 1.05);
    axes(qc, top, (v) => `${Math.round(v)} ms`, c, first, span, true);
    const yOf = (v) => PAD.t + (1 - v / top) * (qc.h - PAD.t - PAD.b);
    stepLine(qc.g, windows, (x) => xOf(x.n, qc.w), (x) => yOf(x.queueMs), c.queue);
    hoverMark(qc, $(queueId), windows, (x) => xOf(x.n, qc.w), c);
  }
}

// Recessive axes: three gridlines with their values at the left, and seconds along the bottom.
function axes({ g, w, h }, top, fmt, c, first, span, seconds = true) {
  g.font = "11px 'Segoe UI', system-ui, sans-serif";
  g.textBaseline = "middle";
  g.lineWidth = 1;
  for (const f of [0, 0.5, 1]) {
    const y = Math.round(PAD.t + (1 - f) * (h - PAD.t - PAD.b)) + 0.5;
    g.strokeStyle = c.grid;
    g.beginPath(); g.moveTo(PAD.l, y); g.lineTo(w - PAD.r, y); g.stroke();
    g.fillStyle = c.ink;
    g.textAlign = "right";
    g.fillText(fmt(top * f), PAD.l - 6, y);
  }
  if (!seconds) return;
  g.textAlign = "center";
  g.textBaseline = "alphabetic";
  const secs = span * WINDOW_S;
  const every = secs > 30 ? 10 : secs > 12 ? 5 : 2;
  for (let s = 0; s <= secs; s += every) {
    const x = PAD.l + (s / secs) * (w - PAD.l - PAD.r);
    // The last one ends at the right edge rather than being cut by it.
    g.textAlign = x + 16 > w ? "right" : "center";
    g.fillText(`${Math.round(s + first * WINDOW_S)} s`, x, h - 4);
  }
}

// A 2px step line through the windows (each holds its value for its 100 ms).
function stepLine(g, windows, xOf, yOf, color) {
  if (!windows.length) return;
  g.strokeStyle = color;
  g.lineWidth = 2;
  g.lineJoin = "round";
  g.beginPath();
  windows.forEach((x, i) => {
    const x0 = xOf(x), y = yOf(x);
    if (i === 0) g.moveTo(x0, y); else g.lineTo(x0, y);
    g.lineTo(xOf({ n: x.n + 1 }), y);
  });
  g.stroke();
}

// The crosshair under the pointer, on the chart it's over and the one paired with it.
function hoverMark({ g, h }, canvas, windows, xOf, c) {
  const fig = canvas.closest(".pt-dir");
  if (!HOVER.canvas || HOVER.canvas.closest(".pt-dir") !== fig || !windows.length) return;
  const w = nearest(windows, HOVER.x, xOf);
  if (!w) return;
  const x = Math.round(xOf(w)) + 0.5;
  g.strokeStyle = c.ink;
  g.lineWidth = 1;
  g.setLineDash([3, 3]);
  g.beginPath(); g.moveTo(x, PAD.t); g.lineTo(x, h - PAD.b); g.stroke();
  g.setLineDash([]);
}

function nearest(windows, px, xOf) {
  let best = null, bestD = Infinity;
  for (const w of windows) {
    const d = Math.abs(xOf(w) - px);
    if (d < bestD) { bestD = d; best = w; }
  }
  return best;
}

// The tooltip: the window under the pointer, in words.
function onHover(ev) {
  const canvas = ev.target.closest("canvas");
  const tip = $("ptTip");
  if (!canvas || !shownId) { HOVER.canvas = null; tip.hidden = true; scheduleDraw(); return; }
  const t = tests.get(shownId);
  const up = canvas.closest(".pt-dir")?.dataset.dir === "up";
  const windows = t ? (up ? t.up : t.down) : [];
  const r = canvas.getBoundingClientRect();
  HOVER.canvas = canvas;
  HOVER.x = ev.clientX - r.left;
  if (!windows.length) { tip.hidden = true; return; }
  const first = windows[0].n, span = Math.max(100, windows[windows.length - 1].n - first + 1);
  const xOf = (x) => PAD.l + ((x.n - first) / span) * (r.width - PAD.l - PAD.r);
  const w = nearest(windows, HOVER.x, xOf);
  tip.hidden = false;
  tip.innerHTML = `<b>${(w.n * WINDOW_S).toFixed(1)} s</b> · ${esc({ ramp: "ramp", drain: "draining", hold: "hold", both: "both ways", done: "done", rest: "at rest" }[w.mode] ?? w.mode)}<br>`
    + `<span class="pt-key sent"></span>Sent ${fmtRate(w.sentKbps)}<br><span class="pt-key arrived"></span>Arrived ${fmtRate(w.rxKbps)}<br>`
    + `<span class="pt-key queue"></span>Queue ${Math.round(w.queueMs)} ms${w.lossPct ? ` · lost ${w.lossPct}%` : ""}`;
  const host = $("pathTest").getBoundingClientRect();
  const left = Math.min(ev.clientX - host.left + 12, host.width - tip.offsetWidth - 8);
  tip.style.left = `${Math.max(8, left)}px`;
  tip.style.top = `${ev.clientY - host.top + 12}px`;
  scheduleDraw();
}

export function initPathTest() {
  const panel = $("pathTest");
  panel.addEventListener("pointermove", (ev) => { if (ev.target.closest("canvas")) onHover(ev); });
  panel.addEventListener("pointerleave", () => { HOVER.canvas = null; $("ptTip").hidden = true; scheduleDraw(); });
  for (const cv of panel.querySelectorAll("canvas")) cv.addEventListener("pointerleave", () => { HOVER.canvas = null; $("ptTip").hidden = true; scheduleDraw(); });
  new ResizeObserver(scheduleDraw).observe(panel);
}
