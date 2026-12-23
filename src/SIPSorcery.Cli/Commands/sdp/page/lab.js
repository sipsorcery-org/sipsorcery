// sdp lab's part of the page: the trace's lines as the CLI writes them (server-sent events from lab/events), the
// lab's controls, drawn from the state it sends (what can be done now), and the lab log, every note in the trace in
// order. An action is a POST to lab, as JSON; the answer is the state after it. inspector.js draws the trace. The
// browser's peer page (peer.js) draws its controls with the same functions. No DOM is touched until something's drawn,
// so the order the states come in is tested with Node.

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

  // A state comes as an action's answer, and is pushed when it changes, so the two can cross: the lab numbers them, and
  // one that's older than the newest there's been isn't shown.
  let newest = first;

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
    if (state.version < newest.version) return;
    newest = state;
    handlers.state(state);
  });
  source.onopen = () => handlers.status(null);
  source.onerror = () => handlers.status("The lab isn't answering: is it still running? Trying again…");
  return {
    async act(body) {
      const state = await post(body);
      if (!state.actions) return state;
      // Its error is still for whoever took the action.
      if (state.version < newest.version) return { ...newest, error: state.error ?? newest.error };
      newest = state;
      return state;
    },
  };
}

async function post(body) {
  try {
    const response = await fetch("lab", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    return await response.json();
  } catch (excp) {
    return { error: `The lab didn't answer: ${excp.message}` };
  }
}

// What each element was last drawn with: one that would be the same is left as it is, so a list that's open stays open.
const drawn = new WeakMap();
function setHtml(el, html) {
  if (drawn.get(el) === html) return false;
  drawn.set(el, html);
  el.innerHTML = html;
  return true;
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

// The controls, the ones of a group (a browser's transceiver) together under its name.
export function controlsHtml(actions, busy) {
  const groups = new Map();
  for (const item of actions) {
    const name = item.a.group ?? "";
    if (!groups.has(name)) groups.set(name, []);
    groups.get(name).push(item);
  }
  return [...groups].map(([name, items]) => (name
    ? `<div class="lab-group"><h4 class="mono">${esc(name)}</h4>${groupHtml(items, busy)}</div>` : groupHtml(items, busy))).join("");
}

function groupHtml(actions, busy) {
  const buttons = actions.filter(({ a }) => !a.choices).map(({ a, i }) => controlHtml(a, i, busy)).join("");
  const choices = actions.filter(({ a }) => a.choices).map(({ a, i }) => controlHtml(a, i, busy)).join("");
  return (buttons ? `<div class="lab-btns">${buttons}</div>` : "") + (choices ? `<div class="lab-choices">${choices}</div>` : "");
}

const CALL_STATES = {
  starting: "starting", waiting: "waiting for a call", calling: "calling", ringing: "ringing", answering: "answering",
  up: "up", failed: "failed", ended: "ended",
};

const MODES = { loopback: "loopback", sip: "SIP", browser: "browser", whip: "WHIP" };

const oursHtml = (state, all, busy) => sideHtml("Our session", state.sides?.ours?.profile, state.sides?.ours?.signalingState,
  pendingHtml("ours", state.sides?.ours?.pending) + controlsHtml(all.filter(({ a }) => a.side === "ours"), busy));

const sideHtml = (title, sub, signalling, body) => `<section class="lab-side"><h3>${esc(title)}`
  + `<span class="sub mono">${esc([sub, signalling].filter(Boolean).join(" · "))}</span></h3>${body}</section>`;

const globalHtml = (all, busy) => `<div class="lab-row">${all.filter(({ a }) => !a.side).map(({ a, i }) => controlHtml(a, i, busy)).join("")}</div>`;

function loopbackHtml(state, all, busy) {
  const theirs = state.sides?.theirs ?? {};
  return globalHtml(all, busy) + `<div class="lab-sides">${oursHtml(state, all, busy)}`
    + sideHtml("Their session", theirs.profile, theirs.signalingState,
      pendingHtml("theirs", theirs.pending) + controlsHtml(all.filter(({ a }) => a.side === "theirs"), busy)) + `</div>`;
}

// The browser's side is a page of its own, and says what it can do.
function browserHtml(state, all, busy) {
  const theirs = state.sides?.theirs ?? {};
  const url = new URL(state.peerPage, location.href).href;
  const open = `<a class="lab-btn primary" href="${esc(state.peerPage)}" target="_blank" rel="noopener">Open the peer page</a>`;
  const body = {
    waiting: `<p class="none">No browser yet. This browser can be the far end, in a window of its own, or open the address in another on this machine:</p>`
      + `<p class="mono lab-url">${esc(url)}</p><div class="lab-btns">${open}</div>`,
    gone: `<p class="none">The browser's page has gone. Open it again for a new session. That starts a new trace, so save this one first if you want it.</p>`
      + `<p class="mono lab-url">${esc(url)}</p><div class="lab-btns">${open}</div>`,
    here: controlsHtml(all.filter(({ a }) => a.side === "theirs"), busy) || `<p class="none">Its controls come with its first report.</p>`,
  }[theirs.page] ?? "";
  return globalHtml(all, busy) + `<div class="lab-sides">${oursHtml(state, all, busy)}`
    + sideHtml("The browser", theirs.browser, theirs.signalingState, body) + `</div>`;
}

function whipHtml(state, all, busy) {
  const whip = state.whip ?? {}, url = new URL(whip.path ?? "whip", location.href).href;
  const next = `The next offer to the same address has a new session, and starts a new trace: save this one first if you want it.`;
  const text = {
    waiting: `<p class="lab-call"><b>Waiting for a WHIP client</b> on this machine. Point OBS, ffmpeg or GStreamer at:</p><p class="mono lab-url">${esc(url)}</p>`
      + `<details><summary>With ffmpeg</summary><pre class="mono">ffmpeg -re -f lavfi -i testsrc=size=640x360:rate=25 -f lavfi -i sine=frequency=440 -pix_fmt yuv420p -c:v libx264 -profile:v baseline -bf 0 -g 50 -c:a libopus -ar 48000 -ac 2 -f whip ${esc(url)}</pre></details>`,
    answered: `<p class="lab-call"><b>Answered</b> <span class="mono">${esc(whip.client ?? "a WHIP client")}</span></p><p class="note">WHIP has the one exchange (RFC 9725), so there's nothing more to change. ${next}</p>`,
    ended: `<p class="lab-call"><b>The client ended the session.</b></p><p class="note">${next}</p>`,
    lost: `<p class="lab-call"><b>The client's connection is lost.</b></p><p class="note">It went without ending the session. ${next}</p>`,
    refused: `<p class="lab-call"><b>Their offer was refused.</b></p><p class="note">The exchange says why. ${next}</p>`,
  }[whip.state] ?? "";
  return text + (whip.state === "waiting" ? `<div class="lab-sides">${oursHtml(state, all, busy)}</div>` : "");
}

function sipHtml(state, all, busy) {
  const call = state.call ?? {};
  const chips = [call.onHold ? "we hold" : null, call.heldByThem ? "they hold" : null].filter(Boolean);
  return `<p class="lab-call"><b>Call ${esc(CALL_STATES[call.state] ?? call.state)}</b>${call.remote ? ` <span class="mono">${esc(call.remote)}</span>` : ""}`
    + chips.map((c) => ` <span class="badge info">${esc(c)}</span>`).join("") + `</p>`
    + (all.length ? controlsHtml(all, busy) : `<p class="none">The controls come when the call is up.</p>`)
    + `<p class="note">There's no control yet for a re-INVITE without an offer, or for an UPDATE: when they send one, the trace says so.</p>`;
}

// Draws the controls into el. Keeps what's being typed in an SDP, and the focus, across a redraw.
export function renderLab(el, state) {
  const focused = document.activeElement;
  const focusKey = el.contains(focused) ? (focused.dataset.sdp ? `[data-sdp="${focused.dataset.sdp}"]` : focused.dataset.act ? `[data-act="${focused.dataset.act}"]` : null) : null;
  const selection = focused?.dataset?.sdp ? [focused.selectionStart, focused.selectionEnd, focused.scrollTop] : null;

  const all = (state.actions ?? []).map((a, i) => ({ a, i }));
  const busy = state.busy;
  const body = ({ loopback: loopbackHtml, browser: browserHtml, whip: whipHtml }[state.mode] ?? sipHtml)(state, all, busy);

  const changed = setHtml(el, `<h2 class="card-h">Lab · ${esc(MODES[state.mode] ?? state.mode)}${busy ? ` <span class="badge info">working…</span>` : ""}</h2>`
    + `<div class="lab-body">${state.error ? `<p class="flag bad" role="alert">${esc(state.error)}</p>` : ""}${body}</div>`);

  if (changed && focusKey) {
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
    // A button with a value turns something on or off, and one with a target is a transceiver's.
    const body = { action: action.action, side: action.side, kind: action.kind, target: action.target, value: action.value };
    if (action.takesSdp) body.sdp = edits[action.side]?.text;
    send(body);
  });
  el.addEventListener("change", (event) => {
    const input = event.target.closest("[data-act]");
    const action = input && getState().actions?.[Number(input.dataset.act)];
    if (!action?.choices) return;
    const value = input.type === "checkbox" ? (input.checked ? "on" : "off") : input.value;
    send({ action: action.action, side: action.side, kind: action.kind, target: action.target, value });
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

// A transport event's line: our connection's states.
const transportText = (e) => [`ICE ${e.iceConnectionState}`, `connection ${e.connectionState}`,
  e.isDtlsClient == null ? null : `DTLS ${e.isDtlsClient ? "client" : "server"}${e.isDtlsComplete ? ", handshake done" : ""}`,
  e.sctpState ? `SCTP ${e.sctpState.toLowerCase()}` : null].filter(Boolean).join(" · ");

// Every note in the trace, in order, with the time into it: the lab's own lines, a call's progress, and the checks';
// and our transport's states as they change.
export function renderLabLog(el, events, since) {
  const notes = events.filter((e) => e.event === "note" || e.event === "transport").map((e) => (e.event === "note" ? e : { at: e.at, text: transportText(e) }));
  if (!notes.length) {
    setHtml(el, `<p class="none panel">Nothing yet.</p>`);
    return;
  }
  const atEnd = el.scrollTop + el.clientHeight >= el.scrollHeight - 4;
  const changed = setHtml(el, `<ol class="lab-log">${notes.map((n) => `<li class="${n.marks?.length ? "warn" : ""}">`
    + `<span class="mono lab-at">${esc(since(n.at))}</span><span>${esc(n.text)}`
    + (n.marks?.length ? `<ul>${n.marks.map((m) => `<li>${esc(m)}</li>`).join("")}</ul>` : "")
    + (n.sdp ? `<details><summary>The SDP</summary><pre class="mono">${esc(n.sdp)}</pre></details>` : "")
    + `</span></li>`).join("")}</ol>`);
  if (changed && atEnd) el.scrollTop = el.scrollHeight;
}
