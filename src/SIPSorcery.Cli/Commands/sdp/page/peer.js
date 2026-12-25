// sdp lab's peer page: a peer connection of the browser's, for the lab's to negotiate with. What the lab sends comes as
// server-sent events from peer/events (a description to take, or something to do that was clicked in the inspector
// page), and what this side sends goes in POSTs to peer: its offers and answers, each with all its candidates, what
// was done here, and its report (peerreport.js) once a second, with the controls it has now.
//
// Everything that touches the peer connection runs in one queue, so a description from the lab never lands in the
// middle of an offer being made here.

import { controlsHtml, wireLab } from "./lab.js";
import { browserName, createFlow, reportOf } from "./peerreport.js";

const $ = (id) => document.getElementById(id);
const REPORT_MS = 1000;
const GATHER_MS = 5000;

const page = crypto.randomUUID();
const browser = browserName(navigator.userAgent);
const flow = createFlow();
const media = new Map();        // sender -> { track, stop, element }: what a sender of ours was given to send
const preferred = new Map();    // transceiver -> the codec put first, by name
const paused = new Map();       // transceiver -> the direction it had before it was set to inactive
const channels = [];
const log = [];
let pc = null;
let audioCtx = null;
let source = null;
let negotiationNeeded = false;
let actions = [];
let error = null;
let channelCount = 0;
let reporting = null;

// ---- The lab ----

async function post(message) {
  const response = await fetch("peer", {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ page, ...message }),
  });
  if (response.status === 404 || response.status === 405) throw new Error("This lab has no browser side: it's started with its browser mode.");
  const reply = await response.json();
  if (reply.gone) leave();
  if (reply.error) throw new Error(reply.error);
  return reply;
}

async function join(takeOver = false) {
  banner(null);
  let reply;
  try {
    reply = await post({ type: "hello", browser, takeOver });
  } catch (excp) {
    banner(`${excp.message}`, "Try again", () => join(takeOver));
    return;
  }
  if (reply.taken) {
    banner("Another page has the lab's session.", "Use this page instead", () => join(true));
    return;
  }
  if (!reply.ok) {
    banner("The lab's session was with a page that's gone, and it can't start another: start the lab again.", "Try again", () => join());
    return;
  }

  create();
  for (const kind of reply.tracks ?? []) pc.addTrack(...give(kind));
  $("layout").hidden = false;

  source = new EventSource(`peer/events?page=${page}`);
  source.onmessage = (event) => receive(JSON.parse(event.data));
  source.onopen = () => banner(null);
  source.onerror = () => {
    if (source?.readyState === EventSource.CLOSED) leave();
    else banner("The lab isn't answering: is it still running? Trying again…");
  };
  reporting = setInterval(() => run(null, report), REPORT_MS);
  run(null, report);
}

function receive(message) {
  if (message.do === "leave") leave();
  else if (message.do === "ping") post({ type: "here" }).catch(() => {});
  else if (message.do === "description") run(`take the lab's ${message.type}`, () => take(message));
  else if (message.do === "act") run(`do "${message.action}"`, () => act(message));
  else if (message.do === "refused") { error = "The lab's side refused this browser's offer: roll it back."; note(error); run(null, report); }
}

// The lab has another page, or has stopped.
function leave() {
  if (!source) return;
  source.close();
  source = null;
  clearInterval(reporting);
  for (const sender of [...media.keys()]) takeBack(sender);
  pc?.close();
  $("layout").hidden = true;
  banner("This page isn't the lab's far end any more: another page is, or the lab has stopped.", "Use this page", () => location.reload());
}

// ---- The queue ----

let queue = Promise.resolve();

// Runs something after what's before it. what is null for a report, whose failure isn't news.
function run(what, action) {
  queue = queue.then(async () => {
    if (!source && what) return;
    try {
      if (what) error = null;
      await action();
    } catch (excp) {
      if (what) {
        const why = excp.name === "Error" ? excp.message : `${excp.name}: ${excp.message}`;
        error = `This browser couldn't ${what}: ${why}`;
        note(error);
        await tell(`Their side couldn't ${what.replace("the lab's", "our")}: ${why}`);
      }
    }
    if (what) await report().catch(() => {});
    draw();
  });
  return queue;
}

const tell = (text) => post({ type: "did", text }).catch(() => {});

// Something done here, for the trace and for this page.
function did(text) {
  note(text);
  return tell(`Their side: ${text}`);
}

function note(text) {
  log.push({ at: new Date(), text });
  if (log.length > 200) log.shift();
}

// ---- The peer connection ----

function create() {
  pc = new RTCPeerConnection();
  pc.onnegotiationneeded = () => { negotiationNeeded = true; };
  pc.onsignalingstatechange = () => { if (pc.signalingState !== "stable") negotiationNeeded = false; };
  pc.onconnectionstatechange = () => { note(`Connection ${pc.connectionState}.`); draw(); };
  pc.ondatachannel = (event) => { channels.push(event.channel); note(`The lab's data channel "${event.channel.label}".`); };
  pc.ontrack = (event) => note(`A track from the lab: ${event.track.kind}, mid ${event.transceiver.mid}.`);
}

// Waits for the candidates, and says so if there are none: ICE can't connect then, and nothing else would say why.
async function gathered() {
  const until = performance.now() + GATHER_MS;
  while (pc.iceGatheringState !== "complete" && performance.now() < until) await new Promise((resolve) => setTimeout(resolve, 20));
  if (!/^a=candidate:/m.test(pc.localDescription.sdp)) {
    await did(`has no ICE candidates${pc.iceGatheringState === "complete" ? "" : ` after ${GATHER_MS / 1000} s`}, so ICE can't connect. `
      + "Firefox can do this to a page that isn't using a microphone or camera: a new Firefox window, or another browser, may have them.");
  }
}

async function offer() {
  await pc.setLocalDescription(await pc.createOffer());
  await gathered();
  note("Sent an offer.");
  await post({ type: "offer", sdp: pc.localDescription.sdp });
}

async function take({ type, sdp }) {
  const crossed = type === "offer" && pc.signalingState === "have-local-offer";
  await pc.setRemoteDescription({ type, sdp });
  if (crossed) await did("rolled its own offer back to take ours (an implicit rollback).");
  note(`Took the lab's ${type}.`);
  if (type !== "offer") return;
  await pc.setLocalDescription(await pc.createAnswer());
  await gathered();
  note("Sent an answer.");
  await post({ type: "answer", sdp: pc.localDescription.sdp });
}

// ---- What it sends ----

function tone() {
  audioCtx ??= new AudioContext();
  const oscillator = audioCtx.createOscillator();
  oscillator.frequency.value = 440;
  const destination = audioCtx.createMediaStreamDestination();
  oscillator.connect(destination);
  oscillator.start();
  return { track: destination.stream.getAudioTracks()[0], stop: () => oscillator.stop() };
}

function counter() {
  const canvas = document.createElement("canvas");
  canvas.width = 320;
  canvas.height = 240;
  $("media").appendChild(canvas);
  // Safari captured no frames from a canvas on the GPU in the interop tests: this one is kept in memory, and each frame
  // is asked for (test/browser's harness.html).
  const ctx = canvas.getContext("2d", { willReadFrequently: true });
  const track = canvas.captureStream(15).getVideoTracks()[0];
  let frame = 0;
  const paint = () => {
    ctx.fillStyle = `hsl(${(frame * 3) % 360}, 60%, 40%)`;
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.fillStyle = "#fff";
    ctx.font = "48px sans-serif";
    ctx.fillText(String(frame++), 24, 140);
    track.requestFrame?.();
  };
  paint();
  const timer = setInterval(paint, 1000 / 15);
  return { track, stop: () => { clearInterval(timer); canvas.remove(); } };
}

// A track to send, and the stream it's in: addTrack's arguments. The sender's entry is made when it's known.
let waiting = [];
function give(kind) {
  const made = kind === "audio" ? tone() : counter();
  waiting.push(made);
  return [made.track, new MediaStream([made.track])];
}

function settle() {
  for (const made of waiting) {
    const sender = pc.getSenders().find((s) => s.track === made.track);
    if (sender) media.set(sender, made); else { made.stop(); made.track.stop(); }
  }
  waiting = [];
}

function takeBack(sender) {
  const made = media.get(sender);
  if (!made) return;
  made.stop();
  made.track.stop();
  media.delete(sender);
}

// ---- The controls ----

const live = () => pc.getTransceivers().map((t, index) => ({ t, index })).filter(({ t }) => t.direction !== "stopped" && t.currentDirection !== "stopped");
const kindOf = (t) => t.receiver.track.kind;
const nameOf = ({ t, index }) => `${kindOf(t)} ${t.mid != null ? `mid ${t.mid}` : `(transceiver ${index}, no mid yet)`}`;

// The codecs a transceiver can put first: what the browser can receive, by name, less the ones that go with another.
function codecNames(kind) {
  const names = (RTCRtpReceiver.getCapabilities?.(kind)?.codecs ?? []).map((c) => c.mimeType.split("/")[1]);
  return [...new Set(names)].filter((n) => !/^(rtx|red|ulpfec|flexfec-03|CN|telephone-event)$/i.test(n));
}

const NO_PREFERENCE = "no preference";
const HOLD = { sendrecv: "sendonly", recvonly: "inactive" }, RESUME = { sendonly: "sendrecv", inactive: "recvonly" };

// The same ones in the same order as our side's (SdpSignallingLab and SdpLabSide), and then what only a browser has:
// replaceTrack, an encoding on or off, and stop.
function controls() {
  const list = [
    { action: "offer", label: "Offer", title: "createOffer and setLocalDescription, and send it with its candidates: the lab answers." },
    { action: "hold", label: "Hold", title: "sendrecv to sendonly, recvonly to inactive (RFC 3264 section 8.4), and offer." },
    { action: "resume", label: "Resume", title: "Back from hold, and offer." },
  ];
  if (pc.signalingState === "have-local-offer") {
    list.push({ action: "rollback", label: "Roll back", title: "setLocalDescription({ type: \"rollback\" })." });
  }
  list.push(
    { action: "add-transceiver", kind: "audio", label: "Add audio", title: "addTransceiver with a tone: an m-line of its own in the next offer." },
    { action: "add-transceiver", kind: "video", label: "Add video", title: "addTransceiver with a canvas: an m-line of its own in the next offer." },
    { action: "restart-ice", label: "Restart ICE", title: "restartIce: the next offer has new credentials." },
    { action: "data-channel", label: "Add a data channel", title: "createDataChannel." });
  for (const item of live()) {
    const { t, index } = item, kind = kindOf(t), group = nameOf(item), target = String(index);
    const active = t.sender.getParameters?.().encodings?.some((e) => e.active !== false);
    list.push(
      t.direction !== "inactive"
        ? { action: "direction", target, group, value: "inactive", label: "Stop it", title: "Its direction set to inactive: it keeps its m-line, and stops once that's negotiated." }
        : { action: "direction", target, group, value: paused.get(t) ?? (t.sender.track ? "sendrecv" : "recvonly"), label: "Start it again", title: "Its direction set back to what it was: it starts once that's negotiated." });
    if (t.sender.track) {
      list.push(
        { action: "remove-track", target, group, label: "Remove its track", title: "removeTrack: the next offer has its m-line without sending, so sendrecv is recvonly." },
        { action: "replace-track", target, group, value: "off", label: "Send no track", title: "replaceTrack(null): it stops sending with no negotiation. Only a browser has this." });
    } else if (/^send/.test(t.direction)) {
      list.push({ action: "replace-track", target, group, value: "on", label: "Send a track", title: "replaceTrack with a track: it sends with no negotiation. Only a browser has this." });
    } else {
      list.push({ action: "add-track", target, group, label: "Add a track", title: "replaceTrack with a track, and its direction set to sendrecv: the next offer has this m-line sendrecv." });
    }
    if (active != null && t.sender.track) {
      list.push({ action: "encoding", target, group, value: active ? "off" : "on", label: active ? "Turn its encoding off" : "Turn its encoding on",
        title: "setParameters with active set on each encoding: no negotiation. Only a browser has this." });
    }
    list.push(
      { action: "remove", target, group, label: "Remove it", title: "RTCRtpTransceiver.stop, which is for good: the next offer has its m-line with port 0. Only a browser has this." },
      { action: "direction", target, group, label: "direction", choices: ["sendrecv", "sendonly", "recvonly", "inactive"], value: t.direction,
        title: "Its direction in the next offer or answer. It doesn't start an exchange." });
    const names = codecNames(kind);
    if (names.length > 1 && t.setCodecPreferences) {
      list.push({ action: "prefer", target, group, kind, label: "codec first", choices: [NO_PREFERENCE, ...names], value: preferred.get(t) ?? NO_PREFERENCE,
        title: "setCodecPreferences: the codec first and the rest after it, in the next offer or answer." });
    }
  }
  return list;
}

// One of the controls, clicked here or in the inspector page. None of them negotiates but the offer.
async function act({ action, kind, target, value }) {
  const item = target != null ? live().find((x) => String(x.index) === target) : null;
  if (target != null && !item) throw new Error(`there's no transceiver ${target}`);
  const t = item?.t, name = item ? nameOf(item) : "";
  switch (action) {
    case "offer":
      return offer();
    case "hold":
    case "resume":
      for (const { t } of live()) t.direction = (action === "hold" ? HOLD : RESUME)[t.direction] ?? t.direction;
      await did(action === "hold" ? "held: sendrecv is sendonly and recvonly is inactive in its offer." : "resumed: sendonly is sendrecv and inactive is recvonly in its offer.");
      return offer();
    case "rollback":
      await pc.setLocalDescription({ type: "rollback" });
      return did("rolled its offer back.");
    case "add-transceiver": {
      const [track, stream] = give(kind);
      pc.addTransceiver(track, { direction: "sendrecv", streams: [stream] });
      settle();
      return did(`added a transceiver for ${kind}: its next offer has it.`);
    }
    case "restart-ice":
      pc.restartIce();
      return did("restarted ICE: its next offer has new credentials.");
    case "data-channel": {
      const channel = pc.createDataChannel(`browser${++channelCount}`);
      channels.push(channel);
      return did(`added a data channel, "${channel.label}".`);
    }
    case "replace-track":
      if (value === "on") {
        await t.sender.replaceTrack(give(kindOf(t))[0]);
        settle();
        return did(`gave ${name} a track (replaceTrack): no negotiation.`);
      }
      await t.sender.replaceTrack(null);
      takeBack(t.sender);
      return did(`took ${name}'s track away (replaceTrack(null)): no negotiation.`);
    case "encoding": {
      const parameters = t.sender.getParameters();
      for (const encoding of parameters.encodings) encoding.active = value === "on";
      await t.sender.setParameters(parameters);
      return did(`turned ${name}'s encoding ${value} (setParameters): no negotiation.`);
    }
    case "remove-track":
      pc.removeTrack(t.sender);
      takeBack(t.sender);
      return did(`removed ${name}'s track (removeTrack): its next offer has the m-line without it.`);
    case "add-track":
      await t.sender.replaceTrack(give(kindOf(t))[0]);
      settle();
      t.direction = "sendrecv";
      return did(`gave ${name} a track (replaceTrack) and set it to sendrecv: its next offer has it.`);
    case "remove":
      t.stop();
      takeBack(t.sender);
      return did(`removed ${name} (stop): its next offer has it with port 0.`);
    case "direction":
      if (value === "inactive" && t.direction !== "inactive") paused.set(t, t.direction);
      t.direction = value;
      return did(`set ${name}'s direction to ${value}: its next offer or answer has it.`);
    case "prefer": {
      const codecs = RTCRtpReceiver.getCapabilities(kindOf(t)).codecs;
      const first = codecs.filter((c) => c.mimeType.split("/")[1] === value);
      t.setCodecPreferences(value === NO_PREFERENCE ? [] : [...first, ...codecs.filter((c) => !first.includes(c))]);
      if (value === NO_PREFERENCE) preferred.delete(t); else preferred.set(t, value);
      return did(`has ${value === NO_PREFERENCE ? "no codec preference" : `${value} first`} for ${name}: its next offer or answer has it.`);
    }
    default:
      throw new Error(`"${action}" isn't something this page does`);
  }
}

// ---- The report ----

const parametersOf = (x) => { try { return x.getParameters?.() ?? null; } catch { return null; } };
const statsOf = async (x) => { try { return [...(await x.getStats()).values()]; } catch { return []; } };

async function report() {
  if (!source) return;
  settle();
  const transceivers = await Promise.all(live().map(async ({ t, index }) => ({
    index, mid: t.mid, kind: kindOf(t), direction: t.direction, currentDirection: t.currentDirection, hasTrack: !!t.sender.track,
    sendParameters: parametersOf(t.sender), receiveParameters: parametersOf(t.receiver),
    senderStats: await statsOf(t.sender), receiverStats: await statsOf(t.receiver),
  })));
  const read = {
    browser, signalingState: pc.signalingState, iceConnectionState: pc.iceConnectionState, connectionState: pc.connectionState, negotiationNeeded,
    transceivers, stats: await statsOf(pc), dtls: pc.getSenders().find((s) => s.transport)?.transport.state ?? pc.sctp?.transport?.state,
    sctp: pc.sctp ? { state: pc.sctp.state, maxMessageSize: Number.isFinite(pc.sctp.maxMessageSize) ? pc.sctp.maxMessageSize : undefined } : null,
    channels: channels.map((c) => ({ label: c.label, id: c.id, state: c.readyState, ordered: c.ordered })),
  };
  actions = controls();
  await post({ type: "report", report: reportOf(read, flow, performance.now()), actions });
}

// ---- Drawing ----

function banner(text, button = null, onClick = null) {
  $("banner").hidden = !text;
  $("banner-text").textContent = text ?? "";
  $("banner-button").hidden = !button;
  $("banner-button").textContent = button ?? "";
  $("banner-button").onclick = onClick;
}

let drawn = "";

function draw() {
  if (!pc || !source) return;
  $("browser").textContent = browser;
  $("chips").replaceChildren(...[`signalling ${pc.signalingState}`, `ICE ${pc.iceConnectionState}`, `connection ${pc.connectionState}`,
    ...(negotiationNeeded ? ["negotiation needed"] : [])].map((text) => Object.assign(document.createElement("span"), { className: "chip mono", textContent: text })));

  // Drawn again only when it's changed, so a list that's open stays open.
  const html = (error ? `<p class="flag bad" role="alert"></p>` : "") + controlsHtml(actions.map((a, i) => ({ a, i })), false);
  if (html + error !== drawn) {
    drawn = html + error;
    $("controls").innerHTML = html;
    if (error) $("controls").querySelector(".flag").textContent = error;
  }

  $("audio").textContent = !audioCtx ? "" : audioCtx.state === "running" ? "The tone is on (it's sent, not played)."
    : "Click anywhere on this page for the tone: a browser keeps a page's audio off until then.";
  $("log").replaceChildren(Object.assign(document.createElement("ol"), { className: "lab-log" }));
  $("log").firstChild.append(...log.map((n) => {
    const item = document.createElement("li");
    item.append(Object.assign(document.createElement("span"), { className: "mono lab-at", textContent: n.at.toLocaleTimeString() }),
      Object.assign(document.createElement("span"), { textContent: n.text }));
    return item;
  }));
}

// ---- Events ----

wireLab($("controls"), { act: async (body) => { await run(`do "${body.action}"`, () => act(body)); return { actions }; } }, () => ({ actions }), () => draw());

// A user gesture is what lets a page's audio run.
document.addEventListener("click", () => audioCtx?.resume().then(draw));

// Not every browser sends this as a page goes: the lab asks a page that hasn't said it whether it's there (ping).
addEventListener("pagehide", () => {
  if (source) navigator.sendBeacon("peer", new Blob([JSON.stringify({ page, type: "bye" })], { type: "application/json" }));
});
// A page the browser kept and brought back has said goodbye: it starts again.
addEventListener("pageshow", (event) => { if (event.persisted) location.reload(); });

join();
