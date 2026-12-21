// sdp lab's part of the page: the trace's lines as the CLI writes them (server-sent events from lab/events), the
// lab's controls, drawn from the state it sends (what can be done now), and the lab log, every note in the trace in
// order. An action is a POST to lab, as JSON; the answer is the state after it. inspector.js draws the trace.

const esc = (t) => String(t ?? "").replace(/[&<>"]/g, (ch) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[ch]));

// Connects to the lab, if the page is a lab's: null if it isn't. handlers: { lines(text[]), state(state), status(text) }.
export async function connectLab(handlers) {
  let response;
  try {
    response = await fetch("lab", { cache: "no-store" });
  } catch {
    return null;
  }
  if (!response.ok || !(response.headers.get("Content-Type") ?? "").startsWith("application/json")) return null;
  const first = await response.json();
  handlers.state(first);

  // Lines come a few at a time: they're handed on together. A timer, not the next frame, as a page in a tab that
  // isn't showing has no frames.
  let batch = [];
  const flush = () => { const lines = batch; batch = []; handlers.lines(lines); };
  const source = new EventSource("lab/events?from=0");
  source.onmessage = (event) => {
    if (!batch.length) setTimeout(flush, 20);
    batch.push(event.data);
  };
  source.addEventListener("lab", (event) => {
    const state = JSON.parse(event.data);
    // A lab started since the page was opened has a trace of its own.
    if (state.started !== first.started) { location.reload(); return; }
    handlers.state(state);
  });
  source.onopen = () => handlers.status(null);
  source.onerror = () => handlers.status("The lab isn't answering: is it still running? Trying again…");
  return { act };
}

async function act(body) {
  try {
    const response = await fetch("lab", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    return await response.json();
  } catch (excp) {
    return { error: `The lab didn't answer: ${excp.message}` };
  }
}

// ---- Controls ----

const edits = {};   // an SDP waiting to be sent, as edited on the page: { [side]: { original, text } }

function pendingHtml(side, pending) {
  if (!pending) return "";
  const edit = edits[side]?.original === pending.sdp ? edits[side] : (edits[side] = { original: pending.sdp, text: pending.sdp });
  const edited = edit.text.replace(/\r\n/g, "\n").trim() !== pending.sdp.replace(/\r\n/g, "\n").trim();
  return `<div class="lab-pending"><div class="lab-pending-h"><b>${esc(pending.type)} waiting to be sent</b>`
    + `<span class="badge ${edited ? "warn" : "info"}" data-edited="${side}">${edited ? "edited" : "as created"}</span></div>`
    + `<label class="sr" for="sdp-${side}">The ${esc(pending.type)}'s SDP</label>`
    + `<textarea class="mono" id="sdp-${side}" data-sdp="${side}" spellcheck="false" rows="10">${esc(edit.text)}</textarea>`
    + `<p class="note">As it will be sent, so not redacted. Edit it and send it: the trace marks it as edited.</p></div>`;
}

function controlHtml(action, i, busy) {
  const title = action.title ? ` title="${esc(action.title)}"` : "";
  if (action.choices && action.action === "hold-before-sending") {
    return `<label class="lab-toggle"${title}><input type="checkbox" data-act="${i}"${action.value === "on" ? " checked" : ""}${busy ? " disabled" : ""}> ${esc(action.label)}</label>`;
  }
  if (action.choices) {
    return `<label class="lab-choice"${title}><span>${esc(action.label)}</span><select data-act="${i}"${busy ? " disabled" : ""}>`
      + action.choices.map((c) => `<option${c === action.value ? " selected" : ""}>${esc(c)}</option>`).join("") + `</select></label>`;
  }
  const primary = action.action === "send" || action.action === "offer" ? " primary" : "";
  return `<button type="button" class="lab-btn${primary}" data-act="${i}"${title}${busy ? " disabled" : ""}>${esc(action.label)}</button>`;
}

function controlsHtml(actions, busy) {
  const buttons = actions.filter(({ a }) => !a.choices).map(({ a, i }) => controlHtml(a, i, busy)).join("");
  const choices = actions.filter(({ a }) => a.choices).map(({ a, i }) => controlHtml(a, i, busy)).join("");
  return (buttons ? `<div class="lab-btns">${buttons}</div>` : "") + (choices ? `<div class="lab-choices">${choices}</div>` : "");
}

const CALL_STATES = {
  starting: "starting", waiting: "waiting for a call", calling: "calling", ringing: "ringing", answering: "answering",
  up: "up", failed: "failed", ended: "ended",
};

// Draws the controls into el. Keeps what's being typed in an SDP, and the focus, across a redraw.
export function renderLab(el, state) {
  const focused = document.activeElement;
  const focusKey = el.contains(focused) ? (focused.dataset.sdp ? `[data-sdp="${focused.dataset.sdp}"]` : focused.dataset.act ? `[data-act="${focused.dataset.act}"]` : null) : null;
  const selection = focused?.dataset?.sdp ? [focused.selectionStart, focused.selectionEnd, focused.scrollTop] : null;

  const all = (state.actions ?? []).map((a, i) => ({ a, i }));
  const busy = state.busy;
  let body = "";

  if (state.mode === "loopback") {
    const global = all.filter(({ a }) => !a.side);
    body += `<div class="lab-row">${global.map(({ a, i }) => controlHtml(a, i, busy)).join("")}</div>`;
    body += `<div class="lab-sides">` + ["ours", "theirs"].map((side) => {
      const s = state.sides?.[side] ?? {};
      return `<section class="lab-side"><h3>${side === "ours" ? "Our session" : "Their session"}`
        + `<span class="sub mono">${esc(s.profile ?? "")}${s.signalingState ? ` · ${esc(s.signalingState)}` : ""}</span></h3>`
        + pendingHtml(side, s.pending)
        + controlsHtml(all.filter(({ a }) => a.side === side), busy) + `</section>`;
    }).join("") + `</div>`;
  } else {
    const call = state.call ?? {};
    const chips = [call.onHold ? "we hold" : null, call.heldByThem ? "they hold" : null].filter(Boolean);
    body += `<p class="lab-call"><b>Call ${esc(CALL_STATES[call.state] ?? call.state)}</b>${call.remote ? ` <span class="mono">${esc(call.remote)}</span>` : ""}`
      + chips.map((c) => ` <span class="badge info">${esc(c)}</span>`).join("") + `</p>`;
    body += all.length ? controlsHtml(all, busy) : `<p class="none">The controls come when the call is up.</p>`;
    body += `<p class="note">There's no control yet for a re-INVITE without an offer, or for an UPDATE: when they send one, the trace says so.</p>`;
  }

  el.innerHTML = `<h2 class="card-h">Lab · ${esc(state.mode === "loopback" ? "loopback" : "SIP")}${busy ? ` <span class="badge info">working…</span>` : ""}</h2>`
    + `<div class="lab-body">${state.error ? `<p class="flag bad" role="alert">${esc(state.error)}</p>` : ""}${body}</div>`;

  if (focusKey) {
    const again = el.querySelector(focusKey);
    if (again) {
      again.focus();
      if (selection) { [again.selectionStart, again.selectionEnd, again.scrollTop] = selection; }
    }
  }
}

// Wires the controls in el to the lab: each control's action is state.actions' at its index.
export function wireLab(el, lab, getState, onState) {
  const send = async (body) => {
    const state = await lab.act(body);
    if (state.actions) onState(state);
    else onState({ ...getState(), error: state.error ?? "The lab turned the action down." });
  };
  el.addEventListener("click", (event) => {
    const button = event.target.closest("button[data-act]");
    if (!button) return;
    const action = getState().actions?.[Number(button.dataset.act)];
    if (!action) return;
    const body = { action: action.action, side: action.side, kind: action.kind };
    if (action.takesSdp) body.sdp = edits[action.side]?.text;
    send(body);
  });
  el.addEventListener("change", (event) => {
    const input = event.target.closest("[data-act]");
    const action = input && getState().actions?.[Number(input.dataset.act)];
    if (!action?.choices) return;
    const value = input.type === "checkbox" ? (input.checked ? "on" : "off") : input.value;
    send({ action: action.action, side: action.side, kind: action.kind, value });
  });
  el.addEventListener("input", (event) => {
    const area = event.target.closest("textarea[data-sdp]");
    if (!area) return;
    const side = area.dataset.sdp;
    if (edits[side]) edits[side].text = area.value;
    const edited = area.value.replace(/\r\n/g, "\n").trim() !== (edits[side]?.original ?? "").replace(/\r\n/g, "\n").trim();
    const badge = el.querySelector(`[data-edited="${side}"]`);
    if (badge) { badge.textContent = edited ? "edited" : "as created"; badge.className = `badge ${edited ? "warn" : "info"}`; }
  });
}

// ---- The lab log ----

// Every note in the trace, in order, with the time into it: the lab's own lines, a call's progress, and the checks'.
export function renderLabLog(el, events, since) {
  const notes = events.filter((e) => e.event === "note");
  if (!notes.length) {
    el.innerHTML = `<p class="none panel">Nothing yet.</p>`;
    return;
  }
  const atEnd = el.scrollTop + el.clientHeight >= el.scrollHeight - 4;
  el.innerHTML = `<ol class="lab-log">${notes.map((n) => `<li class="${n.marks?.length ? "warn" : ""}">`
    + `<span class="mono lab-at">${esc(since(n.at))}</span><span>${esc(n.text)}`
    + (n.marks?.length ? `<ul>${n.marks.map((m) => `<li>${esc(m)}</li>`).join("")}</ul>` : "")
    + (n.sdp ? `<details><summary>The SDP</summary><pre class="mono">${esc(n.sdp)}</pre></details>` : "")
    + `</span></li>`).join("")}</ol>`;
  if (atEnd) el.scrollTop = el.scrollHeight;
}
