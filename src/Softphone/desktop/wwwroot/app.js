// The call page. The browser engine does all the media: it captures the microphone and camera,
// and plays the far end. The host (C#) handles SIP and relays the media, still encoded, between
// the SIP call and the local RTCPeerConnection created here when a call connects.
//
// What the stage shows during a call, from the UX prototype (examples/Softphonev2/prototype/web):
//  - their video, while frames are arriving;
//  - their initial, if video was agreed but nothing is arriving ("No video arriving from X" after
//    2 s; another softphone sends a placeholder while its camera is off, see placeholderTrack, so
//    this means the video has stalled or the far end stopped sending);
//  - an audio-only view, if the call has no video at all: two rows of frequency bars, theirs
//    above the centre line and yours below, with notes when audio isn't flowing one way.
// Call and Video call beside the address place the kind of call; a call ringing in has Answer
// (your camera stays closed, but you see them) and Answer with video. An audio call has no video
// line; "Add video" asks the far end for one (a SIP re-INVITE), and the host then sends a new offer.
// With no call, the stage is Home (home.js): New call (the address bar's list) above Recent; Your
// devices (yourdevices.js) is on it and under a call ringing in.
//
// Several calls at once, as in the prototype: each call the host reports has an entry here (see
// entries), with its own peer connection, <video> element, quality, details and text. The stage
// shows the selected call. One live call at a time, like a desk phone: the call you're talking
// to has the microphone and speaker (audioId), and every other call you're on is held. How it's
// held is the account's Hold setting (holdMode): music on hold, the default, sends them music
// (and on a video call an "On hold" card) with nothing signalled, so media flows both ways and
// no NAT binding closes; SIP hold sends a re-INVITE and silence. A call that isn't the live one
// never gets the microphone: it gets music or silence, never nothing (see quietAudio). Picking a held call (its row, its tile, its number key,
// or Resume) resumes it and holds the live one. Call and Answer hold the live call when you press
// them, not before: typing an address, or looking at a ringing call, History or Accounts, holds
// nothing. When a call ends, nothing resumes on its own: a held call stays held, with Resume.
// An incoming call while you're on one shows as a banner, with Answer (which holds the call you're
// on: its tooltip says so) or Decline.

import { initAccounts, onAccountsState, onAccountMessage, closeAccounts, useAccount, accountName, accountList, takeAccounts, calledAccountName } from "./accounts.js";
import { initHistory, onHistoryMessage, onHistoryState, closeHistory, historyEntries, markSeen, openPeople, renderSide } from "./history.js";
import { prefs, savePref, initSettings } from "./settings.js";
import { initSelfView } from "./selfview.js";
import { normAddress, contactMark, contactMarkEl } from "./contactmark.js";
import { avatarAttr, avatarImage, setAvatar } from "./avatar.js";
import { initContacts, openContacts, onContacts, allContacts, contactFor, saveContact, removeContact, sameUri, mountContacts, contactCount } from "./contacts.js";
import { addressHint, addressTip, dial, fieldText, fieldUri, initAddress, initAddress2, shownAddress } from "./address.js";
import { callStatus, fmtElapsed, initCallList, renderCallTimes, renderCalls, sendsHtml } from "./calllist.js";
import { initDiagnostics, renderInfoLock, setDiagnostics } from "./diagnostics.js";
import { holdAudio, quietAudio, stopHoldMusic } from "./holdmusic.js";
import { initKeypad, keypadOpen, renderKeypad, setKeypadOpen } from "./keypad.js";
import { onDtmfIn, renderHeadAlerts } from "./tonesin.js";
import { analyserFor, drawViz, initLevels, onNativeLevels, startTiles } from "./levels.js";
import { closeMenu, initMenus, openMenu, pickDevice, pickMic, renderMore, selfViewOn, showLoss } from "./menus.js";
import { closeDevices, initYourDevices, renderIndicator, renderYourDevices, stopTests } from "./yourdevices.js";
import { dialDone, homeShown, initHome, renderHome } from "./home.js";
import { initQuality, newQuality, onQuality, renderDetails, renderDock, renderQuality } from "./quality.js";
import { initStreams, noteStreamCalls, onStreamRates, onStreams, renderStreams } from "./streams.js";
import { initConnection, renderConnection } from "./connection.js";
import { initDnd } from "./dnd.js";
import { initLadder, renderLadder } from "./sipladder.js";
import { captureDiagnostics, closeSnapshot, onDiagSaved, onDiagnosticsSaved, onDiagSnapshot, openSnapshot, savedFor, snap } from "./snapshots.js";
import { closeTextForGrid, initRtt, onTextReceived, renderText, renderTextControls, setTextOpen, textOpen } from "./rtt.js";
import { cancelTransfer, initTransfer, renderTransfer, transferNotices, transferState } from "./transfer.js";
import { initGoLive, renderLive } from "./golive.js";
import { forgetPathTest, initPathTest, onPathTest, onPathTestNote, onPathTestResult, renderPathTest } from "./pathtest.js";
import { initNetInput, micToSend, netAudio, netState } from "./netinput.js";
import { $, ICON, initial, log, nativeMedia, post, shortName } from "./util.js";
import { cameraInUse, hasCamera, isTestTrack, openSources, placeholderTrack, retryCamera, sameSources, setHasCamera, showSelfVideo, sourceAvailable, sourceOf, stopPlaceholders, syncCamera, videoToSend, wantedSources } from "./video.js";

const CAMERA_KBPS = 1500;

// A call's diagnostics saved: the link on its ended card, if it's the one on the stage.
onDiagnosticsSaved((id) => { if (id === selectedId) render(); });
const NO_FRAMES_MS = 2000;   // how long without video frames before saying their camera is off
export const NO_AUDIO_MS = 2000;    // how long without audio packets before saying none is arriving

export let local = null;          // our tracks: the microphone during a call, the camera while it's wanted
export let hostState = { calls: [] };   // the host's last state message
// The host's state with the selected call's fields on top (call, remote, reason, incomingVideo,
// text, held, heldByThem), as the page had it when there was one call. See deriveState.
export let state = { call: "idle" };
export let pc = null;             // the selected call's peer connection
export let call = null;           // the selected call's media state, see onMediaOffer
// Answer (false) or Answer with video (true), for the call being answered; null: a call you
// placed, which starts as nextVideo says.
export let answerCamera = null;

// ---- The calls ----
// Every call the host reports, by id: { id, h (the host's view of it), m (its media state, once
// connected), pc, el (its <video>), connectedAt, heldAt, quality, details, codecs, text,
// addingVideo, videoRefused, gone (the host has dropped it, but it's still on the stage) }.
export const entries = new Map();
export let selectedId = null;     // the call on the stage
let detailsShown = "";     // the selected call and its state Call details were last drawn for
export let audioId = null;        // the call with the microphone and speaker
export const sel = () => entries.get(selectedId) ?? null;
// ("agent": a plugin has the call, answering it for you; see PLUGINS.md. It counts as a call, but
// none of your media is on it until you take it over.)
export const isLive = (e) => ["calling", "ringing", "connected", "agent"].includes(e?.h.call);
export const liveEntries = () => [...entries.values()].filter(isLive);
// Newest first, as the Active calls list shows them (and 1–8 pick them).
// Oldest first: a call keeps its place in the list while others come and go, and new ones go at
// the bottom, so where a call is stays where you remember it.
// A call you're placing while on another isn't in it until it's answered (see onNewCall).
export const listed = () => [...entries.values()].filter((e) => !e.gone && !e.pending).sort((a, b) => Number(a.id) - Number(b.id));
export const nameOf = (e) => shortName(e?.h.remote);

function newEntry(id) {
  const el = Object.assign(document.createElement("video"), { className: "remote", autoplay: true, playsInline: true, muted: true });
  el.dataset.call = id;
  if (devices.speaker) el.setSinkId?.(devices.speaker).catch(() => {});
  $("stage").insertBefore(el, $("card"));
  return {
    id, h: { id, call: "idle" }, m: null, pc: null, el, connectedAt: 0, heldAt: 0,
    quality: null, details: null, codecs: null, lastStats: null,
    text: { lines: [], unread: false, bomSent: false, said: false },
    addingVideo: false, videoRefused: false, gone: false,
  };
}

// Ended calls dropped here while the host still lists them (it keeps an ended call a little while):
// not new calls, so they don't come back as one, with their "Call ended" card over Home. Each id
// is forgotten once the host stops listing it.
const dropped = new Set();
function dropEntry(e) {
  if (e.h.call === "ended") dropped.add(e.id);
  forgetPathTest(e.id);
  closeMedia(e);
  e.el.remove();
  entries.delete(e.id);
  if (audioId === e.id) audioId = null;
}

function deriveState() {
  const e = sel();
  const h = e?.h ?? {};
  state = {
    ...hostState,
    call: e ? h.call : "idle", remote: h.remote ?? "", reason: h.reason ?? null,
    incomingVideo: !!h.incomingVideo, text: h.text ?? "off", held: !!h.held, heldByThem: !!h.heldByThem,
  };
  call = e?.m ?? null;
  pc = e?.pc ?? null;
}

// Shows a call on the stage. A connected call that isn't on hold gets the audio (see syncAudio).
export function selectCall(id) {
  if (id === selectedId || !entries.has(id)) return;
  const old = sel();
  selectedId = id;
  if (old?.gone) dropEntry(old);
  if (textOpen) sel().text.unread = false;
  closeMenu();
  log(`selected call ${id} (${nameOf(sel())})`);
  renderText();
  render();
}

// The call you're talking to: connected and not on hold, nor being put on hold. (Normally the
// audio call; while a switch is under way, possibly two.)
export const holdState = (e) => e.holdWanted ?? !!e.h.held;
const talking = () => [...entries.values()].filter((e) => e.h.call === "connected" && !holdState(e));
const liveCall = () => talking().find((e) => e.id === audioId) ?? talking()[0] ?? null;

// A call to yourself (one of your accounts calling another here): the host pairs its two legs
// (h.pair, the other's id). They're one call to you, so neither holds the other, and both have the
// microphone and speaker: you hear each end as the other does.
export const partnerOf = (e) => (e?.h.pair != null ? entries.get(String(e.h.pair)) ?? null : null);
// The call has the microphone and speaker: the audio call, or its partner while that's on too.
export const getsAudio = (e) => e.id === audioId
  || (audioId != null && partnerOf(entries.get(audioId))?.id === e.id && e.h.call === "connected" && !holdState(e));

// Holds every call you're talking to but `keep` (and its partner, a call to yourself): before
// Call or Answer, and when switching calls.
function holdOthers(keep) {
  for (const e of talking()) {
    if (e.id === keep?.id || (keep && partnerOf(e) === keep)) continue;
    holdCall(e, true);
    e.heldForOther = true;   // held for another call, not by you: its partner coming back brings it too
  }
}
// Makes a connected call the one you're talking to: the live one goes on hold, and this one comes
// off hold if it's on it. Anything else (ringing, calling, ended) is only looked at.
// resumed: Resume pressed (the bar's, a grid tile's), which is also the answer to a failed transfer
// on the call (its note goes); switching to a call keeps the note, so its bar shows it.
function goLive(e, resumed = false) {
  if (e?.h.call !== "connected") return;
  holdOthers(e);
  holdCall(e, false, resumed);
  // A call to yourself: its other end comes back with it, if it was held only for another call.
  const p = partnerOf(e);
  if (p?.heldForOther && p.h.call === "connected" && holdState(p)) holdCall(p, false);
}

// The most recent live call other than the selected one, for "Back to …".
const otherLive = () => listed().findLast((e) => e.id !== selectedId && isLive(e)) ?? null;

// ---- Focus and grid views ----
// Focus (the default) shows the selected call, with its controls. Grid shows every active call as
// an equal tile with no buttons (but Resume on a held call's), so it's never in doubt which call a button acts on: picking a
// call there (its tile, its row in Active calls, or its number key) opens it in Focus. The choice
// is remembered (Settings has it too) and only applies with two or more calls. A call ringing in
// isn't one of them: it asks over the call you're on (Answer or Decline), so its arrival never
// switches to the grid. Declined, nothing has changed; answered, it opens in Focus.
export let view = prefs.view === "grid" ? "grid" : "focus";
// The calls in the grid, oldest first like the list: the live ones but those ringing in, and the
// selected one even while it's ending, so it doesn't vanish.
export const gridCalls = () => [...entries.values()].filter((e) => (!e.gone && !e.pending && isLive(e) && e.h.call !== "ringing" && e.h.call !== "agent") || e.id === selectedId)
  .sort((a, b) => Number(a.id) - Number(b.id));
export function inGrid() {
  const e = sel();
  return view === "grid" && !!e && e.h.call !== "ringing" && e.h.call !== "agent" && gridCalls().length + goneTiles().length > 1;
}
// Tiles of calls that have just ended on you, staying a few seconds (renderGrid):
// the outcomes for their rows whose call had a tile. (Before those are set up at start-up: none.)
function goneTiles() {
  try { return outcomes.filter((o) => o.row && tiles.has(o.row.id)); } catch { return []; }
}
export function setView(v) {
  if (v === view) return;
  view = v;
  savePref("view", v);
  log(`view: ${v}`);
  settings?.refresh();
  render();
}
// A call you pick (its row, its tile, its number key) becomes the one you're talking to (goLive):
// a held call resumes, and the live one goes on hold. Picked from the grid, it opens in Focus.
export function focusCall(id) {
  closeHistory(false);
  const fromGrid = inGrid();
  if (entries.get(id)?.h.call === "ringing") answerPicked = id;   // picked: its full answer view
  selectCall(id);
  goLive(entries.get(id));
  if (fromGrid && entries.get(id)?.h.call !== "ringing") setView("focus");
}

// Moves the microphone and speaker to the audio call: its sender gets the microphone, its <video>
// plays; every other call sends no audio and is silent. The selected call takes the audio when it's
// connected and not on hold. A held call sends nothing at all.
export function syncAudio() {
  const s = sel();
  if (s?.h.call === "connected" && !holdState(s) && s.m) audioId = s.id;
  const a = entries.get(audioId);
  if (!a || a.h.call !== "connected" || holdState(a)) audioId = null;
  // Your microphone, or network input's sound in its place (netinput.js).
  const mic = micToSend();
  if (mic) mic.enabled = !(entries.get(audioId)?.m?.muted ?? startMuted());
  for (const e of entries.values()) {
    const on = getsAudio(e);
    e.el.muted = !on;
    // Played by script, not left to autoplay: Chrome pauses a muted autoplaying video while it
    // can't be seen (another call's, or an audio-only call's), and it stays paused when unmuted.
    if (e.el.srcObject && e.el.paused) e.el.play().catch(() => {});
    const sender = e.m?.audioSender;
    // Held by them, even the live call sends silence rather than you, until they resume.
    // No microphone (privacy mode closed it): silence, never nothing.
    const want = on && mic && !e.h.heldByThem ? mic : sender ? quietAudio(e) : null;
    if (sender && sender.track !== want) sender.replaceTrack(want).catch((err) => log(`audio switch failed: ${err.message}`));
  }
  // The music plays only while a call is sending it.
  if (holdAudio && ![...entries.values()].some((e) => e.m?.audioSender?.track === holdAudio.music.stream.getAudioTracks()[0])) stopHoldMusic();
  // The iPhone app: each call's microphone and camera as the page has them (mute, privacy mode,
  // the camera button), when they change. The app picks the call with the microphone the same
  // way (connected, not on hold), and sends hold music or silence on the rest.
  if (nativeMedia) {
    for (const e of entries.values()) {
      if (!e.m?.native) continue;
      const muted = !!(e.m.muted || privacy), camOn = !!(e.m.camOn && e.m.hasVideo && !privacy);
      if (e.m.sentMuted === muted && e.m.sentCamOn === camOn) continue;
      e.m.sentMuted = muted;
      e.m.sentCamOn = camOn;
      post({ type: "native-media", id: e.id, muted, camOn });
    }
  }
}

// ---- What new calls start with ----
// The kind of call is the button you press: Call or Video call, Answer or Answer with video.
// There's no switch, and nothing carries over from one call to the next.
export const params = new URLSearchParams(location.search);
const enterVideo = params.get("call") === "video";   // --video (testing): Enter places a video call
// What a video call you place starts with. Each call takes its own copy when its media is set up
// (e.m.camOn, e.source, e.cameraId), so a change on one call touches neither another nor the next.
//  - camOn: a video call starts with your camera on (it's a video call: that's what the button
//    says), unless the camera list's "Camera off" was picked: then they see your camera-off card
//    until Start video. Settings' Default camera can be Camera off (prefs.cameraOff), kept between
//    runs; Your devices picks it on demand (setStartCamera), back to the default when the last
//    call ends. --camera-off (testing) starts them off too.
//  - source: "camera", or in diagnostics "test" or "bars" (setVideoSource).
// The camera device is devices.camera, with the microphone and speaker.
export const camOnDefault = () => params.get("camera") !== "off" && !prefs.cameraOff;
export const nextVideo = { camOn: camOnDefault(), source: "camera" };
/** The camera list's "Camera off" (false), or a camera picked (true): how the next call starts. */
export function setStartCamera(on) {
  if (nextVideo.camOn === on) return;
  nextVideo.camOn = on;
  log(on ? "camera: on for the next video call" : "camera: off for the next call (your camera-off card)");
  syncCallBtn();
  render();
}
const testAddVideo = Number(params.get("addvideo")) || 0;        // --add-video <s> (testing)
export const testSay = params.get("say") ?? "";                           // --say <text> (testing)

export const localTrack = (kind) => local?.getTracks().find((t) => t.kind === kind) ?? null;
initAddress();

// The saved-contact mark (contactmark.js) after a call's name or address, if it's a contact.
function markContact(node, remote) {
  const c = remote ? contactFor(remote) : null;
  if (c) node.append(contactMarkEl(c.name));
}
// An avatar's initial, and its Gravatar (avatar.js) from the address. The text is only set when
// it changes, so a picture over it isn't dropped and added back on every render.
function setInitial(el, name, address) {
  const text = initial(name);
  if (el.textContent !== text || el.firstChild?.nodeType !== 3) {
    const pic = el.querySelector(":scope > img.av-img");
    el.textContent = text;
    if (pic) el.append(pic);
  }
  setAvatar(el, address);
}

// The microphone is only open during a call (see openMic), or Your devices' mic test. The camera is
// only opened while it's wanted (see wantedSources): a video call with your camera on, or Your
// devices' preview. Otherwise it's off, and the camera's light with it.
// A camera another app (or another copy of this one) is using can't be opened on Windows. That
// isn't "no camera", so it says "Camera in use", and the call sends the placeholder. It is NOT
// retried by itself: the camera is only ever opened because of something you did (Preview,
// placing or answering a video call, Add video, Start video). Otherwise it would start
// streaming on its own the moment the other app let go.
// The microphone, speaker and camera. Empty means the system default.
//  - defaults: Settings' picks, kept between runs. Every call you place or answer starts with them.
//  - devices: what's in use now, and for the call about to start. Your devices and the ▾ menus on
//    Mute and Camera change it, on demand, and only until the last call ends: then it's the
//    defaults again (resetDevices), so a change for one call never becomes the next call's.
export const defaults = { mic: "", speaker: "", camera: "" };
try { Object.assign(defaults, JSON.parse(localStorage.getItem("devices") ?? "{}")); } catch { /* storage unavailable */ }
export const devices = { ...defaults };
const saveDefaults = () => { try { localStorage.setItem("devices", JSON.stringify(defaults)); } catch { /* storage unavailable */ } };
export const MIC_CONSTRAINTS = { echoCancellation: true, noiseSuppression: true, autoGainControl: true };

// Like the camera, the microphone is only open while it's needed: from placing or answering a
// call until it ends. So the mic light (on a webcam, say) is off between calls. Mute is the
// call's: every call starts unmuted.
export let hasMic = false;        // a microphone exists
// Privacy mode, the button at the top (Shift+M), is a hard off: while it's on, the microphone and
// camera are closed, every call gets silence and (on video) your camera-off card, and so does each
// new one. Mute, the camera button and Your devices' tests are disabled, so nothing turns it off
// behind your back: only its button (or Shift+M) does. It holds what each call had before, for
// turning it off again. It's never remembered: the app always starts with it off.
let privacy = null;        // null, or { calls: Map(id -> { muted, camOn }) }
export const privacyOn = () => !!privacy;
const startMuted = () => !!privacy;     // a new call's microphone
export const camStart = () => nextVideo.camOn && !privacy;   // a new video call's camera
let micOpening = null;    // the open in progress, so placing a call and its media share one

async function openDevices() {
  local = new MediaStream();
  try {
    const list = await navigator.mediaDevices.enumerateDevices();
    hasMic = list.some((d) => d.kind === "audioinput");
    setHasCamera(list.some((d) => d.kind === "videoinput"));
  } catch { hasMic = false; setHasCamera(false); }
}

// Opens the microphone (the remembered one, or the default if it's gone) unless it's open.
// Resolves to the track, or null if there's no microphone to be had.
function openMic() {
  if (privacy) return Promise.resolve(null);   // privacy mode: closed, the call gets silence
  if (nativeMedia) return Promise.resolve(null);   // the app's, not the page's
  if (localTrack("audio")) return Promise.resolve(localTrack("audio"));
  micOpening ??= (async () => {
    const open = (id) => navigator.mediaDevices.getUserMedia({ audio: { ...MIC_CONSTRAINTS, ...(id ? { deviceId: { exact: id } } : {}) } });
    try {
      // Exactly ("ideal" isn't always honoured), falling back to the default if it's unplugged.
      const stream = await open(devices.mic).catch((err) => {
        if (!devices.mic) throw err;
        log(`remembered microphone unavailable (${err.name}), using the default`);
        return open("");
      });
      const track = stream.getAudioTracks()[0];
      if (privacy) { track.stop(); return null; }   // turned on while it was opening
      track.enabled = !startMuted();
      local.addTrack(track);
      log(`microphone opened: ${track.label}`);
      return track;
    } catch (err) {
      log(`microphone unavailable: ${err.name} ${err.message}`);
      return null;
    } finally {
      micOpening = null;
      render();
    }
  })();
  return micOpening;
}

function closeMic() {
  const track = localTrack("audio");
  if (!track) return;
  local.removeTrack(track);
  track.stop();
  log("microphone closed");
}

// ---- Media from the host ----

// A new offer arrives when a call connects, and again when video is added to it. Video you
// asked for starts with your camera on; video they added starts with it off, so being sent a
// video request never turns your camera on by itself.
// The host's offer for the call's media: answer it (media-answer). With no offer (the web
// softphone placing a call, where this page's connection goes straight to the far end), make
// one instead (media-offer-made) for a call with or without video, and take the answer from
// media-remote-answer.
async function onMediaOffer(id, sdp, video = false, renegotiate = false) {
  const e = entries.get(id);
  if (!e) return;
  // The web softphone: a re-INVITE on a call that's up (hold, say) is answered, or offered, on
  // the same connection. Rebuilding it would start new ICE and DTLS under the far end's feet.
  if (renegotiate && e.pc && e.m) { await renegotiateMedia(e, sdp); return; }
  const midCall = !!e.m;
  closeMedia(e);
  if (!midCall) e.quality = newQuality();
  else if (e.quality) e.quality.prev = e.quality.audioWindow = null;   // a new peer connection: its counters start again
  // The microphone opens once they answer (onPhase), not while a call you placed rings: the web
  // softphone sets its media up before then, and sends silence until the microphone's open.
  if (e.h.call !== "calling") await openMic();   // usually already opening, from Answer
  // Privacy mode keeps it closed, whatever was pressed.
  // Answer with video, or Video call, opens it unless the camera list says Camera off.
  const wantCamera = !privacy && (e.addingVideo ? true : midCall ? false : (answerCamera ?? true) && camStart());
  e.addingVideo = false;
  if (wantCamera) retryCamera();   // you placed, answered or added video: try the camera again
  // A new call starts with the source and camera last picked; a call that's renegotiating keeps its own.
  e.source ??= nextVideo.source;
  e.cameraId ??= devices.camera;
  const m = {
    // The call has video at all (an m=video line from the host). Read from the offer now, not
    // once the transceivers are set up, or a render in between briefly shows the audio bars.
    hasVideo: sdp ? /^m=video [1-9]/m.test(sdp) : video,
    camOn: wantCamera && sourceAvailable(e.source),
    muted: startMuted(),
    audioSender: null,
    videoSender: null,
    framesDecoded: -1, lastFrameAt: 0,   // when the decoder last produced a frame
    rxPackets: -1, rxChangedAt: performance.now(), rxDead: false,
    txLost: false,               // from the host: their RTCP says none of our audio arrives
    remoteAnalyser: null, localAnalyser: null,
  };
  e.m = m;
  answerCamera = null;   // Answer or Answer with video was for this call only

  // { callId } is for the web softphone's host.js, which watches the page's connections; the
  // browser ignores what it doesn't know.
  const pc = new RTCPeerConnection({ callId: id });
  e.pc = pc;
  const remote = new MediaStream();
  e.el.srcObject = remote;
  pc.ontrack = (ev) => {
    remote.addTrack(ev.track);
    if (ev.track.kind === "audio") m.remoteAnalyser = analyserFor(ev.track);
  };
  pc.onconnectionstatechange = () => {
    log(`call ${id} media ${pc.connectionState}`);
    if (selectedId === id) renderKeypad();   // tones need the call's audio up
  };

  if (sdp) await pc.setRemoteDescription({ type: "offer", sdp });
  else {
    pc.addTransceiver("audio");
    if (video) pc.addTransceiver("video");
  }
  await setUpTransceivers(e);
  // Opens the camera (and puts it on the call) if this is a video call with it on; closes it
  // if nothing wants it. Not awaited: the answer doesn't depend on it.
  syncCamera();
  syncAudio();
  if (micToSend()) m.localAnalyser = analyserFor(micToSend());
  await pc.setLocalDescription(sdp ? await pc.createAnswer() : await pc.createOffer());
  await iceGathered(pc);
  if (e.pc !== pc) return;   // ended meanwhile
  post({ type: sdp ? "media-answer" : "media-offer-made", id, sdp: pc.localDescription.sdp });
  log(`call ${id} media: ${m.hasVideo ? `video${m.camOn ? "" : ", your camera off"}` : "audio only"}${midCall ? " (renegotiated)" : ""}`);

  // The browser only sees the local link to the host, so its own bandwidth estimate would grow
  // without limit. Cap the camera until the relay passes on the far end's feedback.
  if (m.videoSender) {
    const sender = m.videoSender;
    pc.addEventListener("connectionstatechange", async () => {
      if (pc.connectionState !== "connected") return;
      const p = sender.getParameters();
      p.encodings = p.encodings?.length ? p.encodings : [{}];
      p.encodings[0].maxBitrate = CAMERA_KBPS * 1000;
      await sender.setParameters(p).catch((err) => log(`bitrate cap failed: ${err.message}`));
    });
  }
  render();
}

// The senders, once the transceivers exist: audio follows the audio focus (syncAudio), video is
// always sendrecv, camera or not, with the placeholder until the camera goes out, so it can be
// turned on later without renegotiating. Sent now, so video flows from the start.
async function setUpTransceivers(e) {
  const m = e.m;
  for (const tr of e.pc.getTransceivers()) {
    const kind = tr.receiver.track.kind;
    if (kind === "video") {
      if (m.videoSender === tr.sender) continue;
      m.hasVideo = true;
      m.videoSender = tr.sender;
      tr.direction = "sendrecv";
      await tr.sender.replaceTrack(videoToSend(e));
    } else if (kind === "audio" && !m.audioSender) {
      m.audioSender = tr.sender;
      // With a microphone, sendrecv even while privacy mode has it closed (silence goes out),
      // so turning privacy mode off needs no renegotiation.
      tr.direction = localTrack("audio") || hasMic || netAudio() ? "sendrecv" : "recvonly";
    }
  }
}

function iceGathered(pc) {
  return new Promise((resolve) => {
    if (pc.iceGatheringState === "complete") return resolve();
    pc.addEventListener("icegatheringstatechange", () => pc.iceGatheringState === "complete" && resolve());
    setTimeout(resolve, 2000);
  });
}

// The web softphone, mid-call: their re-INVITE's offer (answered here), or a re-offer of ours
// (sdp null: hold or resume, from the Hold button). On hold our side is sendonly, as a SIP phone's is.
async function renegotiateMedia(e, sdp) {
  const pc = e.pc;
  if (sdp) {
    await pc.setRemoteDescription({ type: "offer", sdp });
    await setUpTransceivers(e);
  } else {
    for (const tr of pc.getTransceivers()) {
      if (tr.receiver.track.kind === "audio" || tr.receiver.track.kind === "video") tr.direction = holdState(e) ? "sendonly" : "sendrecv";
    }
  }
  await pc.setLocalDescription(sdp ? await pc.createAnswer() : await pc.createOffer());
  await iceGathered(pc);
  post({ type: sdp ? "media-answer" : "media-offer-made", id: e.id, sdp: pc.localDescription.sdp });
  log(`call ${e.id} media renegotiated${sdp ? " (their re-INVITE)" : holdState(e) ? " (hold)" : " (resume)"}`);
  syncCamera();
  render();
}

// Their answer to the offer this page made. Video they turned down (port 0) means no video.
async function onMediaAnswer(id, sdp) {
  const e = entries.get(id);
  if (!e?.pc) return;
  await e.pc.setRemoteDescription({ type: "answer", sdp });
  if (e.m?.hasVideo && !/^m=video [1-9]/m.test(sdp)) {
    e.m.hasVideo = false;
    e.videoRefused = true;
    syncCamera();
    log("they didn't take video");
    onVideoRefused(e);
  }
  render();
}

// The iPhone app: the call's audio and video are the app's (native), not this page's. The page
// keeps what it shows of them (e.m), with no connection of its own; the app draws the video.
function onMediaNative(id, video) {
  const e = entries.get(id);
  if (!e) return;
  const midCall = !!e.m;
  closeMedia(e);
  if (!midCall) e.quality = newQuality();
  // The camera as onMediaOffer has it: on for video you placed, answered with or added; off for
  // video they added, or Answer without video.
  const wantCamera = video && !privacy && (e.addingVideo ? true : midCall ? false : (answerCamera ?? true) && camStart());
  e.m = {
    native: true,
    hasVideo: video,
    camOn: wantCamera,
    muted: startMuted(),
    audioSender: null, videoSender: null,
    framesDecoded: -1, lastFrameAt: 0,
    rxPackets: -1, rxChangedAt: performance.now(), rxDead: false,
    txLost: false,
    remoteAnalyser: null, localAnalyser: null,
  };
  answerCamera = null;
  e.addingVideo = false;
  log(`call ${id} media: ${video ? "video" : "audio only"}, the app's own${midCall ? " (renegotiated)" : ""}`);
  render();
  if (video) watchNativeLayout();
}

// The iPhone app's video is native, in views under the web view. The page says where each call's
// goes (its <video> element's box, on the stage or in its grid tile) and leaves that clear (the
// iOS CSS, while html has native-video). Checked every frame while a call has native video, as
// the stage's bar animates, and sent when it changes, with the page's colour for round the edges.
let nativeLayoutSent = "", nativeLayoutFrame = 0;
let nativeSelfSent = null;   // the self view as the iPhone app last heard it
let nativeRoute = null;      // the iPhone app: where the call's audio goes ({ name, kind }), for the ▾ by Mute
function watchNativeLayout() {
  if (!nativeMedia || nativeLayoutFrame) return;
  const tick = () => {
    const calls = [];
    for (const e of entries.values()) {
      if (!e.m?.native || !e.m.hasVideo || !e.el.isConnected || e.el.offsetParent === null) continue;
      const r = e.el.getBoundingClientRect();
      if (r.width < 2 || r.height < 2) continue;
      const radius = parseFloat(getComputedStyle(e.el.closest(".stage, .tile-feed") ?? e.el).borderRadius) || 0;
      calls.push({ id: e.id, x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height), radius });
    }
    const live = [...entries.values()].some((e) => e.m?.native && e.m.hasVideo);
    document.documentElement.classList.toggle("native-video", live);
    const bg = getComputedStyle(document.documentElement).getPropertyValue("--page").trim();
    const sent = JSON.stringify({ calls, bg });
    if (sent !== nativeLayoutSent) {
      nativeLayoutSent = sent;
      post({ type: "native-layout", calls, bg });
    }
    nativeLayoutFrame = live ? requestAnimationFrame(tick) : 0;
  };
  nativeLayoutFrame = requestAnimationFrame(tick);
}

function closeMedia(e) {
  e.pc?.close();
  e.pc = null;
  e.lastStats = null;
  for (const a of [e.m?.remoteAnalyser, e.m?.localAnalyser]) a?.source?.disconnect();   // the iPhone app's have none
  e.m = null;
  e.el.srcObject = null;
  stopPlaceholders();
}

// Camera on or off during a video call, for that call only. Off swaps in the placeholder, then
// closes the camera (unless another call is still sending it). Not on in privacy mode.
export async function setCamera(on, e = sel()) {
  // The iPhone app's camera is its own: the page only says (syncAudio, from render).
  if (e?.m?.native && e.m.hasVideo) {
    if (on && privacy) return;
    e.m.camOn = on;
    log(`call ${e.id}: camera ${on ? "on" : "off"}`);
    render();
    return;
  }
  if (!e?.m?.videoSender || !(hasCamera || sourceOf(e) !== "camera")) return;
  if (on && privacy) return;
  e.m.camOn = on;
  if (on) retryCamera();   // try again, because you asked
  if (!on && !holdState(e)) await e.m.videoSender.replaceTrack(placeholderTrack(e));
  log(`call ${e.id}: camera ${on ? "on" : "off"}`);
  render();
  await syncCamera();
}
initLevels();
initRtt();
initKeypad();
initTransfer();
initGoLive();
initNetInput();
initQuality();
initPathTest();

// ---- Rendering the state ----

export function stageMode() {
  if (state.call !== "connected" || !call) return "card";
  // A connection test call: its panel (pathtest.js), where the call's video would be.
  if (sel()?.h.test) return "test";
  if (!call.hasVideo) return "audio";
  if (call.native) return "video";   // the app draws it, under the page
  return performance.now() - call.lastFrameAt < NO_FRAMES_MS ? "video" : "nocam";
}

// New calls go alongside the others, up to the host's limit.
const callsFull = () => liveEntries().length >= (hostState.maxCalls ?? 8);
// Why a new call can't be placed now, or null. Every way of calling goes by it: Call, Enter in
// the address bar, a contact's Call in People, Call back, so none of them can get round it. One
// unanswered call you've placed at a time (calling or ringing out, or the Calling… banner over
// another call); calls ringing in, connected or held don't count, so Call & hold still works.
// A cancelled one stops counting at once, before the host reports it's ended.
export function callBlocked() {
  if (callsFull()) return "That's as many calls as there can be: end one to call again";
  const out = [...entries.values()].find((e) => e.h.outgoing && e.h.call === "calling" && !e.cancelled);
  return out ? `Wait for ${nameOf(out)} to answer, or cancel it, to place another call` : null;
}
// Call's and Video call's enabled state and tooltips: off while callBlocked says so, or there's
// nothing to call. On every change to the address field (typing, ×, a suggestion, paste) as well
// as in render.
export function syncCallBtn() {
  const blocked = callBlocked();
  const empty = !$("address").value.trim();
  const kept = liveCall();
  for (const [btn, video] of [[$("callBtn"), false], [$("videoCallBtn"), true]]) {
    btn.disabled = !!blocked || empty;
    btn.title = blocked ?? (empty ? "Type a number or address to call"
      : kept ? `${video ? "Video call" : "Call"}, and put ${nameOf(kept)} on hold`
      : !video ? "Call: your camera stays closed (Enter)"
      : privacy ? "Video call: privacy mode is on, so they'll see your camera-off card (Ctrl+Enter)"
      : `Video call: your camera ${nextVideo.camOn ? "on" : "off at the start: they'll see your camera-off card"} (Ctrl+Enter)`);
  }
}

export function render() {
  deriveState();
  syncAudio();
  const grid = inGrid();
  if (grid && textOpen) closeTextForGrid();
  const { call: phase, remote, reason } = state;
  const live = phase === "calling" || phase === "ringing" || phase === "connected";
  const connected = phase === "connected" && !!call;
  const name = shortName(remote);
  const e = sel();
  // New calls go alongside the others, up to the host's limit.
  const full = callsFull();
  $("address").disabled = full;
  $("address").placeholder = $("xferAddr").placeholder = addressHint();
  $("address").title = $("xferAddr").title = addressTip();
  $("info").hidden = phase !== "connected";
  $("stage").classList.toggle("head", phase === "connected");
  const shown = shownAddress(remote, e ? e.h.account ?? null : state.account);
  renderInfoLock();
  // The call header: a saved contact's name on top (with the mark), the address under it with
  // the timer, as a phone's call screen has it; otherwise the address on top.
  const headContact = remote ? contactFor(remote) : null;
  $("infoName").textContent = headContact ? headContact.name : shown;
  $("infoName").title = headContact ? `${headContact.name} (saved contact): ${shown}` : shown;
  $("infoContact").hidden = !headContact;
  if (headContact && $("infoContact").dataset.name !== headContact.name) {
    $("infoContact").replaceChildren(contactMarkEl(headContact.name));
    $("infoContact").dataset.name = headContact.name;
    $("infoContact").title = "Saved contact";
  }
  $("infoAddr").hidden = !headContact;
  $("infoAddr").textContent = headContact ? shown : "";
  $("infoAddr").title = shown;
  for (const x of entries.values()) x.el.classList.toggle("sel", x.id === selectedId);

  // Call and Video call beside the address. No Video call if video is off (--no-video).
  // The selected call's source, or before a call the one it'll start with.
  const camAvailable = hasCamera || sourceOf(e) !== "camera" || !!call?.native;
  const videoAllowed = state.videoAllowed !== false;
  // Just Call and Video call, on a call too: that the call you're on goes on hold is in the
  // tooltip (syncCallBtn), and plain enough once you've done it.
  const callHtml = `${ICON.phone}<span>Call</span>`, videoHtml = `${ICON.video}<span>Video call</span>`;
  if ($("callBtn").innerHTML !== callHtml) $("callBtn").innerHTML = callHtml;
  if ($("videoCallBtn").innerHTML !== videoHtml) $("videoCallBtn").innerHTML = videoHtml;
  $("videoCallBtn").hidden = !videoAllowed;
  syncCallBtn();

  // The stage.
  const mode = stageMode();
  const stage = $("stage");
  if (stage.dataset.mode !== mode) {
    stage.dataset.mode = mode;
    log(`stage: ${mode}`);
    if (mode === "audio") requestAnimationFrame(drawViz);
  }
  // Call details follow the selected call: redrawn when it changes, connects or ends (and as the
  // host's details and the codecs arrive).
  const detailsKey = `${selectedId}:${state.call}`;
  if (detailsKey !== detailsShown) { detailsShown = detailsKey; renderDetails(); }
  renderPathTest(e, mode === "test" && !grid);
  setInitial($("nocamInitial"), name, remote);
  $("nocamNote").textContent = connected && Date.now() - e.connectedAt > NO_FRAMES_MS ? `No video arriving from ${name}` : "";
  setInitial($("vizThem"), name, remote);
  $("vizThem").title = name;
  const note = (id, text, bad) => {
    const el = $(id);
    el.hidden = !text;
    el.classList.toggle("bad", !!bad);
    el.firstElementChild.textContent = text || "";
  };
  // On hold, either way round, the held note says it all: no warnings about audio under it.
  const onHold = connected && (holdState(e) || state.heldByThem);
  note("noteThem", connected && !onHold && call.rxDead ? `No audio arriving from ${name}` : "", true);
  note("noteMe", !connected ? "" : call.txLost && !onHold ? `${name} isn't getting your audio` : call.muted ? "You're muted" : "", connected && call.txLost && !onHold);

  // Self view: only on a video call, and always what they see: your camera, or the placeholder
  // while it's off. A note on top says why the camera isn't showing. Before a call there's none:
  // Your devices has the preview.
  const selfViewApplies = connected && call.hasVideo;
  const showSelf = !!local && selfViewApplies && selfViewOn;
  const sv = $("selfViewBtn");
  sv.hidden = !selfViewApplies;
  sv.setAttribute("aria-pressed", String(selfViewOn));
  sv.title = `${selfViewOn ? "Hide" : "Show"} your self view (V). They still see you.`;
  if (!sv.innerHTML) sv.innerHTML = `${ICON.selfView}<span>Self view</span>`;
  const camOn = connected && call.camOn;
  const selfText = !showSelf ? null : privacy ? "Privacy mode" : !camAvailable ? "No camera" : cameraInUse && sourceOf(e) === "camera" ? "Camera in use"
    : !camOn ? "Camera off" : null;
  showSelfVideo(showSelf);
  // The iPhone app draws the self view itself, in a corner of the call's video.
  if (nativeMedia && nativeSelfSent !== selfViewOn) {
    nativeSelfSent = selfViewOn;
    post({ type: "native-self", on: selfViewOn });
  }
  $("selfOff").hidden = !selfText;
  $("selfOffText").textContent = selfText ?? "";
  if (!sameSources(wantedSources(), openSources())) syncCamera();

  // The control bar, under the stage once a call's been answered (connected, or on hold), and
  // until the last one ends: before that there's nothing for it to do. Home and a call ringing
  // in have Your devices instead. Mute and Camera are split buttons: the ▾ picks the device; the
  // button itself is for the call you're on, and only that call.
  const answered = [...entries.values()].some((x) => x.h.call === "connected");
  if ($("controls").hidden === answered) {
    $("controls").hidden = !answered;
    if (!answered && (openMenu === "mic" || openMenu === "cam" || openMenu === "more")) closeMenu();
  }
  const setBtn = (el, icon, text) => {
    const html = `${icon}<span>${text}</span>`;
    if (el.innerHTML !== html) el.innerHTML = html;
  };
  const muted = !!call && call.muted;
  const mute = $("muteBtn");
  mute.disabled = !hasMic || !call || !!privacy;
  mute.setAttribute("aria-pressed", String(hasMic && muted));
  // What pressing it does, as on the camera button; red while you're muted.
  mute.title = !hasMic ? "No mic found"
    : privacy ? "Privacy mode is on: your microphone stays closed until you turn it off (Shift+M)"
    : !call ? "Mute, for the call you're on (the ▾ picks the microphone and speaker)"
    : muted ? "Unmute: they'll hear you (M)" : "Mute: they won't hear you (M)";
  setBtn(mute, muted || !hasMic ? ICON.micOff : ICON.mic, !hasMic ? "No mic" : muted ? "Unmute" : "Mute");
  // While muted on a call, a red mic by the timer (in the call header) says so.
  const pill = $("mutedPill");
  pill.hidden = !(live && hasMic && muted);
  if (!pill.hidden && !pill.innerHTML) { pill.innerHTML = `${ICON.micOff}<span>You're muted</span>`; pill.title = "You're muted"; }

  // Camera: during a video call it turns your camera on and off, for that call; on an audio call
  // it's Add video, unless video can't be had. Before a call it's disabled: the ▾ picks the camera,
  // and Your devices has the preview. Privacy mode disables it.
  const cam = $("camBtn");
  // (A connection test's video line is the probe's: no camera on it.)
  const canAdd = connected && !call.hasVideo && videoAllowed && !e.videoRefused && !e.h.test;
  const lockedTitle = "Privacy mode is on: your camera stays closed until you turn it off (Shift+M)";
  if (connected && !call.hasVideo) {
    cam.disabled = !canAdd || e.addingVideo || !!privacy;
    cam.setAttribute("aria-pressed", "false");
    setBtn(cam, canAdd ? ICON.video : ICON.videoOff, e.addingVideo ? "Adding video…" : canAdd ? "Add video" : "No video");
    cam.title = privacy && canAdd ? lockedTitle : canAdd ? "Add video to this call. They'll be asked; some phones can't."
      : e.videoRefused ? "Their phone doesn't do video" : e.h.test ? "A connection test call has no video" : "Video is turned off";
  } else {
    const on = connected && call.camOn;
    cam.disabled = !connected || !camAvailable || !videoAllowed || !!privacy;
    cam.setAttribute("aria-pressed", String(connected && camAvailable && videoAllowed && !on));
    setBtn(cam, camAvailable && on ? ICON.video : ICON.videoOff,
      // What pressing it does, as on the mic button: the video, whatever its source.
      !videoAllowed ? "No video" : !camAvailable ? "No camera" : on ? "Stop video" : "Start video");
    cam.title = !videoAllowed ? "Video is turned off" : !camAvailable ? "No camera found"
      : privacy ? lockedTitle
      : !connected ? "Your camera, for a video call you're on (the ▾ picks it; Your devices has a preview)"
      : on ? "Stop video: they'll see your camera-off card" : "Start video: turn your camera on";
  }
  $("camMenuBtn").disabled = !videoAllowed;

  renderTextControls(phase);
  renderKeypad();
  // New keys (DTMF) or text on this call that you haven't seen, at the header's right: after the
  // keypad and text panels, which may have just closed.
  renderHeadAlerts();
  renderTransfer();
  renderLive();
  renderMore();   // the ⋯ at phone width, from the buttons above
  renderDock();
  // Hold: a re-INVITE. On hold the stage says so, with Resume.
  const hold = $("holdBtn");
  hold.disabled = !connected;
  hold.setAttribute("aria-pressed", String(connected && state.held));
  setBtn(hold, state.held ? ICON.play : ICON.pause, state.held ? "Resume" : "Hold");
  hold.title = !connected ? "Hold, during a call" : state.held ? "Take the call off hold (H)" : "Put the call on hold (H)";
  // The state card: what this call is doing now. On hold, at the bottom of the stage, how long
  // (amber after a minute), sitting over Resume on the control bar and pointing down at it (that
  // button is the one way back, and glows while held); or that they've put you on hold. A
  // transfer under way, in the middle of the stage (.busy): how it's going, with × (ours) or Cancel (theirs), and On
  // hold under it if it is (no pointer: that's the transfer's to settle). End on the bar still
  // ends the call.
  const heldNote = $("heldNote");
  // A transfer's card closed with × stays closed until that transfer is over (e.xferClosed).
  for (const x of entries.values()) if (x.xferClosed && transferState(x)?.key !== x.xferClosed) delete x.xferClosed;
  const xsAll = connected ? transferState(e) : null;
  const xs = xsAll && e.xferClosed !== xsAll.key ? xsAll : null;
  heldNote.hidden = !(connected && (state.held || state.heldByThem || xs));
  const pointing = !heldNote.hidden && state.held && !xs;
  const long = pointing && Date.now() - e.heldAt > 60000;
  if (!heldNote.hidden) {
    const holdText = state.held ? `On hold · ${fmtElapsed(Date.now() - e.heldAt)}` : state.heldByThem ? `${name} put you on hold` : "";
    $("heldText").textContent = xs ? xs.text : holdText;
    $("heldText").title = xs?.title ?? "";
    $("heldSub").hidden = !(xs && holdText);
    $("heldSub").textContent = xs ? holdText : "";
    heldNote.classList.toggle("long", long);
    heldNote.classList.toggle("busy", !!xs);
    // A transfer: in the notices' shape (icon, who, how it's going), like how it ends.
    $("heldIcon").innerHTML = xs ? ICON.transfer : "";
    $("heldWho").hidden = !xs;
    $("heldWho").textContent = xs ? nameOf(e) : "";
    $("heldCancel").hidden = !xs?.cancel;
    $("heldCancel").title = xs?.cancel ?? "";
    $("heldClose").hidden = !xs?.close;
    $("heldClose").title = xs?.close ?? "";
  }
  heldNote.classList.toggle("point", pointing);
  // Resume on the bar glows while the call is held: a few pulses when it goes on hold, again at
  // a minute, and a steady amber ring between.
  hold.classList.toggle("attn", pointing);
  hold.classList.toggle("attn-long", long);
  placeHeldNote();
  // End is for a connected call. A call you're placing is cancelled from its card, beside who
  // you're calling, as a call ringing in is declined from its card.
  const hang = $("hangupBtn");
  hang.disabled = phase !== "connected";
  setBtn(hang, ICON.hangup, "End");
  for (const b of [$("micMenuBtn"), $("camMenuBtn")]) if (!b.innerHTML) b.innerHTML = ICON.chevronDown;
  // The iPhone: the ▾ shows where the call's audio goes (the earpiece, the speaker or a headset,
  // as AirPods come and go) and opens the app's list of them.
  if (nativeMedia && nativeRoute) {
    const mb = $("micMenuBtn");
    const kind = ["speaker", "headset"].includes(nativeRoute.kind) ? nativeRoute.kind : "iphone";
    if (mb.dataset.route !== kind) {
      mb.innerHTML = ICON[kind === "speaker" ? "speaker" : kind === "headset" ? "headset" : "phone"];
      mb.dataset.route = kind;
    }
    const label = `Audio: ${nativeRoute.name}. Choose where it goes`;
    if (mb.title !== label) { mb.title = label; mb.setAttribute("aria-label", label); }
  }

  // The card: everything but a connected call.
  const actions = $("cardActions");
  actions.replaceChildren();
  const title = $("cardTitle"), sub = $("cardSub");
  const button = (cls, text, onclick) => Object.assign(document.createElement("button"), { className: `btn ${cls}`, textContent: text, onclick });
  renderAgentLines(phase === "agent" ? e : null);
  switch (phase) {
    case "idle":
      title.textContent = "Ready";
      sub.textContent = "Type an address above to start a call.";
      // Desktop: say why the account calls go out from isn't registered (Manage accounts has more).
      if (state.accounts && state.registration === "failed")
        sub.textContent = `${state.account} isn't registered: ${state.registrationDetail || "no reason given"}.`;
      break;
    case "calling":
      title.textContent = shown;
      markContact(title, remote);
      sub.textContent = e?.h.test ? `Calling for a connection test${e.h.testRelay ? ", through the relay" : ""}…` : "Calling…";
      actions.append(button("btn-danger", "Cancel", () => post({ type: "hangup", id: selectedId })));
      break;
    case "ringing": {
      if (ringingUnpicked()) {
        // Several ringing and none picked: they're in the banner above, all alike.
        title.textContent = `${allRinging().length} calls ringing`;
        sub.textContent = "Answer one above, or pick a name to see that call.";
        break;
      }
      title.textContent = shown;
      markContact(title, remote);
      sub.textContent = `${sel()?.h.test ? `Connection test from ${name}` : state.incomingVideo ? "Incoming video call" : "Incoming call"}${(() => { const n = calledAccountName(sel()?.h.account); return n ? ` to ${n}` : ""; })()}`;
      actions.append(button("btn-danger", "Decline", () => post({ type: "decline", id: selectedId })));
      // Answer: you see them (on a video call), your camera stays closed. Answer with video, only
      // when they offered it, opens it too. With another call going, either holds it: the
      // tooltips say so, as Call's does.
      const live = liveCall();
      const holdTail = live ? `, and put ${nameOf(live)} on hold` : "";
      const offered = state.incomingVideo && state.videoAllowed !== false;
      // A connection test: Accept, and the two phones measure the connection between them.
      const test = !!sel()?.h.test;
      setBtn(answerBtn, ICON.phone, test ? "Accept" : "Answer");
      answerBtn.title = test ? `Accept${holdTail}: your phone and ${name}'s measure the connection between you, for about half a minute. You can talk meanwhile. (A)`
        : offered ? `Answer${holdTail}: you'll see them; your camera stays closed (A)` : `Answer${holdTail} (A)`;
      actions.append(answerBtn);
      if (offered) {
        setBtn(answerVideoBtn, ICON.video, "Answer with video");
        answerVideoBtn.title = privacy ? `Answer with video${holdTail}: privacy mode is on, so they'll see your camera-off card` : `Answer with your camera on${holdTail}`;
        actions.append(answerVideoBtn);
      }
      // A plugin that answers calls (Settings, Plugins): send this one to it now.
      const answerer = hostState.plugins?.on ? hostState.plugins.answerer : null;
      if (answerer) {
        const send = button("", `Send to ${answerer}`, () => post({ type: "plugin-send", id: selectedId }));
        send.title = `${answerer} answers it for you; you can take the call over from it`;
        actions.append(send);
      }
      if (lastPhase !== "ringing" || lastSelected !== selectedId) answerBtn.focus();
      break;
    }
    case "agent": {
      // A plugin has the call (answering it, or talking to them): what it says is happening, the
      // last few lines said, and Take over (the call is yours: it holds the one you're on) or End.
      const h = e.h;
      title.textContent = shown;
      markContact(title, remote);
      sub.textContent = `${h.agent}: ${h.agentStatus || "Answering…"}`;
      const live = liveCall();
      const take = button("btn-primary", "Take over", () => takeOver(selectedId));
      take.title = `Talk to them yourself: ${h.agent} hangs up${live ? `, and ${nameOf(live)} goes on hold` : ""}`;
      actions.append(button("btn-danger", "End", () => post({ type: "hangup", id: selectedId })), take);
      break;
    }
    case "connected":
      title.textContent = shown;
      markContact(title, remote);
      sub.textContent = "Connecting media…";
      break;
    case "ended": {
      title.textContent = shown || "Call ended";
      sub.textContent = reason || "Call ended";
      // In diagnostics mode, once they're saved (snapshots.js), a link to the call's diagnostics.
      const saved = document.body.classList.contains("diag") ? savedFor(e.id) : null;
      if (saved) {
        const open = document.createElement("button");
        open.type = "button";
        open.className = "link-btn";
        open.textContent = "Open diagnostics";
        open.onclick = () => openSnapshot(saved.entryId, saved.name);
        sub.append(" · ", open);
      }
      // Back to the call you're on, or with none, Close: Home now, rather than in a few seconds.
      const back = otherLive();
      if (back) actions.append(button("", `Back to ${nameOf(back)}`, () => selectCall(back.id)));
      else {
        const close = button("", "Close", () => closeEnded(e));
        close.title = "Back to Home (Esc)";
        actions.append(close);
      }
      break;
    }
  }
  // Your devices under a call ringing on the stage: what the call will use, and a quick change.
  // Under a call you're placing: what it's using, read-only (the ▾ menus change it once answered).
  const ringDevices = phase === "ringing" && !ringingUnpicked();
  const callingDevices = phase === "calling";
  $("cardDevices").hidden = !ringDevices && !callingDevices;
  $("card").classList.toggle("with-devices", ringDevices || callingDevices);
  if (ringDevices) renderYourDevices($("cardDevices"), "ring");
  else if (callingDevices) renderYourDevices($("cardDevices"), "calling", e);
  // No call: Home in the card's place.
  $("card").hidden = homeShown();
  // Privacy mode on a call: a note says what they get, with Turn off.
  const pn = $("privacyNote");
  pn.hidden = !(connected && privacy) || grid;
  if (!pn.hidden) $("privacyNoteText").textContent = `Privacy mode: ${name} hears silence${call.hasVideo ? " and sees your camera-off card" : ""}`;
  renderNotices();
  renderGrid(grid);

  // Answer or Answer with video is for that call only (onMediaOffer uses it, then clears it); one
  // that wasn't answered mustn't carry over to the next.
  if (phase !== "ringing" && phase !== "connected") answerCamera = null;
  lastPhase = phase;
  lastSelected = selectedId;
  renderQuality();
  renderStreams();
  renderConnection();
  renderLadder();

  renderCalls();
  renderPrivacy();
  renderHome();
  renderIndicator();
}

// Every 5 s during a call: what's arriving and leaving on the selected call, for the log (and for testing).
async function statsLine(e) {
  if (!e?.pc) return;
  const now = {};
  (await e.pc.getStats()).forEach((r) => {
    if (r.type === "inbound-rtp" || r.type === "outbound-rtp") now[`${r.type}-${r.kind}`] = r;
  });
  const fps = (k, field) => {
    const a = e.lastStats?.[k], b = now[k];
    return a && b ? (((b[field] ?? 0) - (a[field] ?? 0)) / ((b.timestamp - a.timestamp) / 1000)).toFixed(1) : "-";
  };
  const vin = now["inbound-rtp-video"], ain = now["inbound-rtp-audio"];
  log(`stats (call ${e.id}): video in ${fps("inbound-rtp-video", "framesDecoded")} fps ${vin?.frameWidth ?? 0}x${vin?.frameHeight ?? 0} ${vin?.decoderImplementation ?? ""}, ` +
      `video out ${fps("outbound-rtp-video", "framesEncoded")} fps, audio in ${fps("inbound-rtp-audio", "packetsReceived")} pkt/s lost ${ain?.packetsLost ?? "-"} concealed ${ain?.concealedSamples ?? "-"} level ${(ain?.audioLevel ?? 0).toFixed(3)}, ` +
      `audio out ${fps("outbound-rtp-audio", "packetsSent")} pkt/s, stage ${$("stage").dataset.mode}`);
  e.lastStats = now;
}

// The state card, on hold, sits over Resume on the control bar with its pointer on the button:
// left where the button's middle is, kept inside the stage.
function placeHeldNote() {
  const note = $("heldNote");
  const clear = () => { note.style.left = ""; note.style.removeProperty("--tail-x"); };
  if (note.hidden || !note.classList.contains("point")) return clear();
  const stage = $("stage").getBoundingClientRect(), btn = $("holdBtn").getBoundingClientRect();
  if (!btn.width) return clear();
  const w = note.offsetWidth, x = btn.left + btn.width / 2 - stage.left;
  const left = Math.max(16, Math.min(stage.width - w - 16, x - w / 2));
  note.style.left = `${left}px`;
  note.style.setProperty("--tail-x", `${Math.max(14, Math.min(w - 14, x - left))}px`);
}
new ResizeObserver(placeHeldNote).observe($("stage"));
// A click on the card pulses Resume again: "it's down there".
$("heldNote").addEventListener("click", (ev) => {
  if (ev.target.closest("button") || !$("heldNote").classList.contains("point")) return;
  const b = $("holdBtn");
  b.classList.remove("attn-again"); void b.offsetWidth; b.classList.add("attn-again");
});
$("holdBtn").addEventListener("animationend", (ev) => { if (ev.animationName === "attn-again") $("holdBtn").classList.remove("attn-again"); });

// Once a second: the selected call's timer, every call's time in the list, and how long held
// calls have been held.
export function tick() {
  const e = sel();
  if (e?.h.call === "connected" && e.connectedAt) {
    const s = Math.floor((Date.now() - e.connectedAt) / 1000);
    if (s > 0 && s % 5 === 0) statsLine(e);
    $("timer").textContent = `${String(Math.floor(s / 60)).padStart(2, "0")}:${String(s % 60).padStart(2, "0")}`;
  }
  if (inGrid() || [...entries.values()].some((x) => x.h.held)) render();
  else renderCallTimes();
  if (!$("incoming").hidden) renderNotices();   // how long each ringing call has waited
}
setInterval(tick, 1000);

// ---- The calls: the host's state, and acting on them ----

// Every state message: new calls get an entry, changed ones move on, and ones the host has
// dropped go (unless one is on the stage, where it stays, ended, until you pick another).
function onState(msg) {
  hostState = msg;
  const seen = new Set();
  const listed = new Set((msg.calls ?? []).map((h) => h.id));
  for (const id of dropped) if (!listed.has(id)) dropped.delete(id);
  for (const h of msg.calls ?? []) {
    if (dropped.has(h.id)) continue;
    seen.add(h.id);
    let e = entries.get(h.id);
    const isNew = !e;
    if (isNew) { e = newEntry(h.id); entries.set(h.id, e); }
    // A new call (ringing in, or one you've placed) clears the call bar's notice: that's old news.
    if (isNew && h.call !== "ended") clearHeadEnded();
    const was = e.h.call, wasHeld = !!e.h.held, wasWith = e.h.remote;
    e.h = h;
    if (h.call === "ringing") e.ringAt ||= Date.now();   // how long it's waited, in the ringing banner's list
    // Transferred, by them or to us: the same call, with someone else now. Its timer starts again.
    if (was === "connected" && h.call === "connected" && wasWith && h.remote !== wasWith) {
      log(`call ${e.id}: now with ${h.remote} (was ${wasWith})`);
      e.connectedAt = Date.now();
      e.heldAt = 0;
    }
    // Hold settled: the host has done what was asked, or has nothing out and has had time to
    // start it (so it was turned down). Then the host's word is what counts.
    if (e.holdWanted !== undefined && !h.holdBusy && (!!h.held === e.holdWanted || Date.now() - e.holdAskedAt > 1000)) delete e.holdWanted;
    if (h.held && !e.heldAt) e.heldAt = Date.now();
    else if (!h.held) e.heldAt = 0;
    // On hold the call sends no video; resumed, the camera (or placeholder) goes back on it.
    if (!!h.held !== wasHeld) syncCamera();
    if (isNew) onNewCall(e);
    if (h.call !== was) onPhase(e);
    if (h.call === "connected" && was !== "connected") clearAddressOnAnswer(e);
  }
  for (const e of [...entries.values()]) {
    if (seen.has(e.id)) continue;
    if (e.h.call !== "ended") { e.h = { ...e.h, call: "ended", reason: e.h.reason ?? "Call ended" }; onPhase(e); }
    if (e.id === selectedId) e.gone = true;
    else dropEntry(e);
  }
  // The call on the stage ended (declined, or they gave up) with no call going but others still
  // ringing: the stage goes to them, as it would have had it been empty when they rang (the
  // banner's list if several, the answer view if one), not the ended call's card.
  const s = sel(), ringingNow = allRinging();
  if (ringingNow.length && (!s || s.gone || s.h.call === "ended") && liveEntries().every((x) => x.h.call === "ringing")) {
    answerPicked = null;
    selectCall(ringingNow[0].id);
  }
  // The microphone closes when the last call ends (it opens with Call or Answer), and the devices
  // go back to Settings' defaults for the next one.
  const live = liveEntries().length > 0;
  if (!live) closeMic();
  if (hadLive && !live) resetDevices();
  hadLive = live;
  // A plugin asking to answer your calls (PLUGINS.md) waits for your answer in Settings: the
  // gear says so. Settings, if it's open, shows the plugins as they are now.
  const asking = (msg.plugins?.connected ?? []).filter((c) => c.state === "waiting");
  $("settingsBtn").classList.toggle("attn", asking.length > 0);
  $("settingsBtn").title = asking.length ? `Settings: ${asking[0].name} is asking to answer your calls` : "Settings";
  settings?.refresh();
}
let hadLive = false;   // a call was going at the last state message

// The last call's over: what's in use goes back to Settings' defaults, so the next call you place
// or answer starts with them, whatever was changed on demand for this one.
function resetDevices() {
  const changed = Object.keys(defaults).filter((k) => devices[k] !== defaults[k]);
  if (nextVideo.camOn !== camOnDefault()) { nextVideo.camOn = camOnDefault(); changed.push("camera off"); }
  if (!changed.length) return;
  Object.assign(devices, defaults);
  log(`devices back to the defaults: ${changed.join(", ")}`);
  syncCamera();
  render();
}

// An ended call's card, closed (Close, or Esc) with nothing else going: Home straight away.
function closeEnded(e) {
  if (selectedId !== e?.id || e.h.call !== "ended" || liveEntries().length) return false;
  dropEntry(e);
  selectedId = null;
  render();
  return true;
}

function onNewCall(e) {
  const s = sel();
  // A call ringing in is seen whatever you're doing: anything modal closes.
  if (!e.h.outgoing && e.h.call !== "agent") for (const d of document.querySelectorAll("dialog[open]")) if (d.matches(":modal")) { log(`closing ${d.id || "a dialog"}: call ${e.id} ringing`); d.close(); }
  if (e.h.outgoing) e.placedVideo = placedVideo;
  // A call you place while on another (now on hold) goes on the stage, as the first
  // one does (Calling…, with its own card), and into the list. Unanswered, the stage goes back to
  // the call you were on (still on hold: resuming it is your choice) and its row says why for a
  // few seconds (onPlacedEnded).
  if (e.h.outgoing && isLive(s) && !s.gone) {
    e.over = true;
    selectedId = e.id;
    log(`calling ${nameOf(e)} (call ${e.id}) over call ${s.id}`);
  // A call you place goes on the stage. So does one ringing while the stage has no live call;
  // otherwise it rings as a banner over the call you're on.
  } else if (e.h.outgoing || !isLive(s)) {
    if (s?.gone) dropEntry(s);
    selectedId = e.id;
  }
}

function onPhase(e) {
  // A call you placed with Accounts open leaves you there until it's answered; then it closes (an
  // unsaved edit is dropped) and the call is selected. (People closes as soon as you call.)
  if (e.h.call === "connected" && !e.connectedAt && e.h.outgoing) {
    closeHistory(false);
    closeAccounts();
    if (!e.pending && selectedId !== e.id) selectCall(e.id);
  }
  if (e.h.call === "connected" && (e.pending || e.over)) {
    // The call placed over another is answered: now it's a call, in the list and on the stage
    // (in Focus), with the one you were on held.
    e.pending = e.over = false;
    selectCall(e.id);
    goLive(e);
    setView("focus");
  }
  if (e.h.call === "connected" && !e.connectedAt) {
    e.connectedAt = Date.now();
    // Answered: now the microphone opens (a call you placed rang with it closed) and goes on the call.
    openMic().then((track) => {
      if (track && e.m && !e.m.localAnalyser) e.m.localAnalyser = analyserFor(track);
      syncAudio();
      render();
    });
    if (e.id === selectedId) {
      renderText();
    }
    if (testAddVideo) setTimeout(() => { if (e.m && !e.m.hasVideo && e.id === selectedId) $("camBtn").click(); }, testAddVideo * 1000);
  } else if (e.h.call === "ended") {
    // Its Call details, Streams and Call quality are kept with its history entry (snapshots.js),
    // taken before its media goes; then the tabs clear.
    captureDiagnostics(e);
    // Not while calling or ringing: in the web softphone the page's connection is the call's
    // own, and it's set up (offer or answer) before the call connects.
    closeMedia(e);
    if (audioId === e.id) audioId = null;
    // A call you placed over another, not answered (not cancelled: you know why): the notices say why.
    if (e.pending && !e.cancelled) onPlacedEnded(e);
    // The call on the stage ended: its keypad and text panels close (docked or not), so the
    // stage is back to its full width for the ended call's card.
    if (e.id === selectedId && (keypadOpen || textOpen)) {
      if (keypadOpen) setKeypadOpen(false);
      if (textOpen) setTextOpen(false, false);
      log(`call ${e.id} ended: keypad and text closed`);
    }
    // Said in the call bar whichever call it was (one in the background, or in Grid, too).
    noticeEnded(e);
    // A call you placed that didn't go through stays on the stage a few seconds, its
    // card saying why (with Back to … or Close), before the stage goes on; cancelled, it just goes.
    if (e.id === selectedId && placedFailed(e)) {
      setTimeout(() => { if (selectedId === e.id && entries.get(e.id) === e) leaveEnded(e); }, PLACED_STAY_MS);
    } else if (e.id === selectedId) leaveEnded(e);
  }
}

// Answers a ringing call, holding the call you're on, and opens it in Focus (as picking a call
// from the grid does). video: Answer with video, your camera on; otherwise it stays closed.
export function answerCall(id, video = false) {
  const e = entries.get(id);
  if (e?.h.call !== "ringing") return;
  closeMenu();
  answerCamera = !!video && !!e.h.incomingVideo;
  closeDevices();   // the call takes the devices over
  holdOthers(e);
  openMic();
  // video: for the iPhone app, which asks for the camera before answering.
  post({ type: "answer", id, ...(answerCamera ? { video: true } : {}) });
  if (selectedId !== id) selectCall(id);
  setView("focus");
}

function declineCall(id) { post({ type: "decline", id }); }

// Takes a call over from the plugin on it, as answering one: the call you're on goes on hold,
// the microphone opens, and it's on the stage. (The host then offers its media, as on answering.)
export function takeOver(id) {
  const e = entries.get(id);
  if (e?.h.call !== "agent") return;
  closeMenu();
  answerCamera = false;
  closeDevices();
  holdOthers(e);
  openMic();
  post({ type: "take-over", id });
  if (selectedId !== id) selectCall(id);
  setView("focus");
}

// The plugin's last few lines on the call (the call card's, under what it says is happening).
function renderAgentLines(e) {
  const list = $("cardLines");
  const lines = e?.h.agentLines ?? [];
  list.hidden = !lines.length;
  const sig = JSON.stringify(lines);
  if (list.dataset.sig === sig) return;
  list.dataset.sig = sig;
  list.replaceChildren(...lines.map((l) => {
    const li = document.createElement("li");
    li.className = l.speaker === "agent" ? "agent" : "caller";
    const who = Object.assign(document.createElement("b"), { textContent: l.speaker === "agent" ? e.h.agent : nameOf(e) });
    li.append(who, document.createTextNode(` ${l.text}`));
    return li;
  }));
}

// Holds or resumes a call. Compared with what was last asked for, not what the host has done
// yet, so a quick switch back and forth still ends where you left it (the host sends the
// re-INVITEs for a call one at a time).
function holdCall(e, hold, resumed = false) {
  if (e?.h.call !== "connected") return;
  if (holdState(e) === hold) {
    // Resume on a call that's already live (or on its way): still the answer to a failed transfer.
    if (resumed && !hold && e.h.transfer?.status === "failed") post({ type: "hold", id: e.id, hold, resumed });
    return;
  }
  e.holdWanted = hold;
  e.heldForOther = false;   // (holdOthers sets it after)
  e.holdAskedAt = Date.now();
  log(`${hold ? "holding" : "resuming"} call ${e.id} (${nameOf(e)})`);
  post({ type: "hold", id: e.id, hold, resumed });
  render();   // the audio moves now (syncAudio), and "Holding…" shows if the host queues it
  syncCamera();   // the "On hold" card, or the camera back
}

// ---- The notices ----
// One stack, in the middle of the stage over a call (at the top over a ringing call's card), for
// what needs your answer and what just happened, one at a time, the same way for each: icon,
// who, what, then the buttons, the main one last, and × for what only needs seeing.
// Decisions first, oldest first: a call ringing while you're on another, a transfer they're
// asking you to take, a call you're placing over another (Calling… until it's answered: then it's
// in the list and on the stage). Then outcomes: a call you placed over another that wasn't
// answered (Call again, until you close it), a transfer that's over, video they
// didn't take (it goes by itself). Clicking the name opens that call (a ringing one: the answer
// view). More than one: "+N more" drops down a list of the rest inside it (scrolling past a few),
// each with its own buttons, and Dismiss all declines every call and transfer waiting and clears
// the outcomes, so you can stay on the call you're on (a call you're placing stays: it's yours).
let incomingOpen = false;
let answerPicked = null;   // a ringing call you picked (its name, row or tile): it gets the full answer view
const allRinging = () => [...entries.values()].filter((e) => e.h.call === "ringing").sort((a, b) => Number(a.id) - Number(b.id));
// One ringing call on the stage has it to itself (the full answer view). Several ringing, with
// one of them on the stage, they're all in the notices, the same list as over a call, and stay
// there as you switch between them: the notices are every call waiting, the stage the one you're
// looking at. Until you pick one (its name, its row) the stage just says how many.
const ringingInBanner = () => sel()?.h.call === "ringing" && allRinging().length > 1;
const ringingUnpicked = () => ringingInBanner() && selectedId !== answerPicked;
const pickRinging = (id) => { answerPicked = id; closeHistory(false); selectCall(id); render(); };
const ringingWait = (e) => fmtElapsed(Date.now() - (e.ringAt ||= Date.now()));
// With more than one account, which one they're calling: "Calling Carol" (a transfer to an account
// on this phone rings here too, and without it reads as some other call).
const ringingWhat = (e, many) => {
  const to = calledAccountName(e.h.account);
  const kind = e.h.test ? (to ? `Connection test to ${to}` : "Connection test")
    : e.h.incomingVideo ? (to ? `Video call to ${to}` : "Video call") : (to ? `Calling ${to}` : "Calling");
  return `${kind}${many ? ` · ${ringingWait(e)}` : ""}`;
};
// Two ringing with the same name but from different addresses: each says its address too, so
// you can tell which is which (the same both ways, the waiting time is what tells them apart).
const ringingAddr = (e) => (e.h.remote ?? "").replace(/^.*</, "").replace(/>.*$/, "").replace(/^sips?:/i, "");
const ringingWho = (e, ringing) => {
  const n = nameOf(e), same = ringing.filter((r) => nameOf(r) === n);
  return new Set(same.map(ringingAddr)).size > 1 ? `${n} · ${ringingAddr(e)}` : n;
};

// Outcomes kept here (the host lets an unanswered call go after a few seconds; a refused video
// is only a message): { key, callId, who, whoTitle, what, title, icon, tone, action, at }. One
// with a button stays until you use it or close it; one without goes after OUTCOME_MS (a line
// along its foot runs down meanwhile), the clock stopped while the pointer is on the notices.
// { call: id } is one about that call (network input's): it shows with the call, in its bar while
// it's on the stage and on its tile in Grid, not in the notices; { ttl } is how long it stays,
// button or not.
const OUTCOME_MS = 8000;
// The call bar's notice (a call that ended on you, or one you placed that wasn't answered): there
// for HEAD_MS, the last HEAD_FADE_MS of it fading out.
const HEAD_MS = 4000, HEAD_FADE_MS = 2000;
// A call in the background (or in Grid) that ended on you: its row in the calls panel stays this
// long, amber, saying so, then fades and folds away (calllist.js). Not the call bar: that's the
// call on the stage's.
export const ROW_MS = 4000;
const outcomes = [];
let noticesHeldAt = null;   // the pointer's on the notices (or the call bar's), since then
export function pushOutcome(o) {
  const i = outcomes.findIndex((x) => x.key === o.key);
  if (i >= 0) outcomes.splice(i, 1);
  const at = Date.now();
  outcomes.push({ ...o, at, until: o.ttl ? at + o.ttl : o.action ? null : at + (o.head ? HEAD_MS : o.row ? ROW_MS : OUTCOME_MS) });
  render();
}
// The outcomes' clocks stop while the window is hidden (minimised), so one isn't gone before
// you've seen it (back, the call bar's notice pulses once more), and while the pointer is on
// the notices or the call bar's notice. Both are looked at afresh every tick (not kept from
// mouseenter/mouseleave, which a notice closed under the pointer never gets, leaving every
// clock stopped).
let lastTick = Date.now(), wasAway = false;
setInterval(() => {
  const tickNow = Date.now(), step = tickNow - lastTick;
  lastTick = tickNow;
  const away = document.hidden;
  const held = (!$("incoming").hidden && $("incoming").matches(":hover")) || (!$("headEnded").hidden && $("headEnded").matches(":hover"))
    || !!document.querySelector("#callList .call-row.gone:hover, #tiles .tile.gone:hover, #callList .call-row.noted:hover, #tiles .tile.noted:hover");
  noticesHeldAt = held ? noticesHeldAt ?? tickNow : null;
  if (away || held) { for (const o of outcomes) if (o.until) o.until += step; }
  if (!away && wasAway && !$("headEnded").hidden) {
    const b = $("headEnded");
    b.classList.remove("again"); void b.offsetWidth; b.classList.add("again");
  }
  wasAway = away;
  fadeHeadEnded();
  if (away || held) return;
  const n = outcomes.length;
  for (let j = outcomes.length - 1; j >= 0; j--) if (outcomes[j].until && outcomes[j].until <= tickNow) outcomes.splice(j, 1);
  if (outcomes.length !== n) render();
}, 250);
// A new call: the call bar's notice goes.
function clearHeadEnded() {
  const n = outcomes.length;
  for (let j = outcomes.length - 1; j >= 0; j--) if (outcomes[j].head) outcomes.splice(j, 1);
  if (outcomes.length !== n) render();
}
// The calls panel's rows for calls that have just ended on you (calllist.js).
export const goneRows = () => outcomes.filter((o) => o.row);
// What just happened on a call that's still on (video they didn't take), for its row
// and tile, shaped as a transfer's outcome is there: { row: call id, what, tone, dismiss }.
export const callNotes = () => outcomes.filter((o) => o.note != null).map((o) => ({ ...o, row: o.note, dismiss: () => dropOutcome(o.key) }));
export function dropOutcome(key) {
  const i = outcomes.findIndex((x) => x.key === key);
  if (i >= 0) { outcomes.splice(i, 1); render(); }
}
// Why a call you placed wasn't answered, in a few words after their name: the host's sentence,
// with its SIP status, goes in the tooltip.
const END_WORDS = {
  404: "wasn't found", 604: "wasn't found", 486: "is busy", 600: "is busy", 603: "declined the call",
  408: "didn't answer", 480: "didn't answer", 487: "didn't answer",
  401: "· the call wasn't allowed", 403: "· the call wasn't allowed", 407: "· the call wasn't allowed",
  488: "can't take this call's media", 606: "can't take this call's media",
  502: "couldn't be reached", 503: "couldn't be reached", 504: "couldn't be reached",
};
function endWords(reason) {
  const r = reason || "Call ended";
  const rang = /^Not answered: rang for (\d+) s/.exec(r);
  if (rang) return `didn't answer · rang ${rang[1]} s`;
  const code = /(?:said|\()\s*(\d{3})\b/.exec(r)?.[1];
  return END_WORDS[code] ?? (code ? "· the call failed" : `· ${r}`);
}
// The call on the stage ended: no "Call ended" card. The stage goes straight on to what's next
// (another call you're on, a call still ringing, or Home). If they ended it (or it dropped), the
// call's bar says so for a few seconds (× closes it sooner): who, why, and how long it lasted;
// so does a call you placed that wasn't answered (declined, busy, no answer), with why. One you
// hung up on, or declined, says nothing (you know), nor does a missed call (Recent has it). In diagnostics mode, once they're saved, its
// diagnostics are a link on it.
function noticeEnded(e) {
  if (e.cancelled) return;
  const reason = e.h.reason || "Call ended";
  if (e.connectedAt) {
    // A call you were on: said only if you didn't end it (you hung up, or your transfer of it
    // went through: you know), in the call's bar at the top of the stage (renderHeadEnded).
    const yours = reason === "You hung up" || (e.h.transfer?.role === "out" && e.h.transfer?.status === "done");
    // The call on the stage, with nothing to go back to: its bar. One in the background, any in
    // Grid, or the stage going back to another call: its row in the calls panel, where it was
    // (the bar is the call on the stage's, and would read as that one).
    const row = inGrid() || e.id !== selectedId || !!otherLive();
    if (!yours) {
      pushOutcome({
        key: `end-${e.id}`, who: nameOf(e), whoTitle: e.h.remote, what: `${reason} · ${fmtElapsed(Date.now() - e.connectedAt)}`,
        icon: ICON.hangup, tone: /fail|closed|couldn't|no audio/i.test(reason) ? "bad" : "info", diagFor: e.id,
        head: !row, row: row ? { id: e.id, remote: e.h.remote, reason } : null,
      });
    }
  } else if (e.h.outgoing ? reason !== "You hung up" : reason !== "Declined") {
    if (e.h.outgoing) onPlacedEnded(e);
    // A missed call says nothing here: Recent has it (and its "N missed").
    // The call on the stage: its bar; one in the background (or in Grid): its row.
    else if (reason !== "Missed call") {
      const row = inGrid() || e.id !== selectedId || !!otherLive();
      pushOutcome({ key: `end-${e.id}`, who: nameOf(e), whoTitle: e.h.remote, what: reason, icon: ICON.phone, tone: "bad", diagFor: e.id,
        head: !row, row: row ? { id: e.id, remote: e.h.remote, reason } : null });
    }
  }
}
// The call on the stage ended: on to what's next.
function leaveEnded(e) {
  const back = otherLive();
  if (back) selectCall(back.id);
  else selectedId = null;
  dropEntry(e);
  render();
}
// A call you placed that wasn't answered (declined, busy, no answer, or it failed): who and why,
// in the call's bar like a call that ended on you; amber, or red if it failed. No Call again:
// Recent has it. The host's sentence, with its SIP status, is the tooltip.
// A call you placed, on the stage, that wasn't answered and that you didn't cancel:
// its card stays PLACED_STAY_MS saying why, instead of a notice.
const PLACED_STAY_MS = 4000;
const placedFailed = (e) => e.h.outgoing && !e.connectedAt && !e.cancelled && (e.h.reason || "") !== "You hung up" && !inGrid();
function onPlacedEnded(e) {
  if (e.id === selectedId && placedFailed(e)) return;   // its card says it
  const what = endWords(e.h.reason);
  const failed = what.startsWith("·") || /found|couldn't|can't/.test(what);
  // With another call to go back to (or in Grid, or not on the stage), its row says
  // why for a few seconds (goneRow), not the bar of the call the stage goes back to.
  const row = inGrid() || e.id !== selectedId || !!otherLive();
  pushOutcome({
    key: `out-${e.id}`, who: nameOf(e), whoTitle: e.h.remote, what: row ? what.replace(/^· /, "") : what, text: `${nameOf(e)} ${what}`,
    title: [e.h.remote, e.h.reason].filter(Boolean).join(": "), icon: ICON.hangup, tone: failed ? "bad" : "info", diagFor: e.id,
    head: !row, row: row ? { id: e.id, remote: e.h.remote, reason: e.h.reason } : null,
  });
}
// A test call their phone answered with the probe turned down: it's an ordinary call now.
function onPathTestRefused(e, text) {
  if (!e) return;
  pushOutcome({
    key: `pathtest-${e.id}`, callId: e.id, who: nameOf(e), whoTitle: e.h.remote, what: "can't do connection tests",
    title: text, icon: ICON.phone, tone: "info",
    ...(!inGrid() && e.id === selectedId ? { head: true } : { note: e.id }),
  });
}

function onVideoRefused(e) {
  if (!e) return;
  pushOutcome({
    key: `video-${e.id}`, callId: e.id, who: nameOf(e), whoTitle: e.h.remote, what: "didn't take video",
    title: "Their phone turned video down: the call carries on as audio", icon: ICON.videoOff, tone: "info",
    // On the call: the stage's, its bar; one in the background (or in Grid), its row
    // and tile, as a transfer's outcome is (noteRow).
    ...(!inGrid() && e.id === selectedId ? { head: true } : { note: e.id }),
  });
}

// Everything in the notices now, in order: { key, icon, who, whoTitle, onWho, ringId (marks the
// ringing call on the stage), what, title, tone, actions: [{ label | icon, title, cls, fn }],
// dismiss (×), bulk (what Dismiss all does with it) }.
function noticeItems() {
  const all = ringingInBanner();
  const ringing = allRinging().filter((e) => all || e.id !== selectedId);
  // Just "Answer": with a call going, it holds that one, and the tooltip says so.
  const live = liveCall();
  const holdTail = live ? `, and put ${nameOf(live)} on hold` : "";
  const items = ringing.map((e) => ({
    key: `ring-${e.id}`, icon: e.h.incomingVideo ? ICON.video : ICON.phone, ringId: e.id,
    who: ringingWho(e, ringing), whoTitle: `${e.h.remote}: show the answer view`, onWho: () => pickRinging(e.id),
    what: (many) => ringingWhat(e, many), tone: "warn",
    actions: [
      { label: "Decline", cls: "btn btn-danger", fn: () => declineCall(e.id) },
      { label: "Answer", title: `Answer${holdTail}`, cls: "btn btn-primary", fn: () => { incomingOpen = false; answerCall(e.id); } },
      ...(e.h.incomingVideo && state.videoAllowed !== false
        ? [{ icon: ICON.video, title: `Answer with video${holdTail}`, cls: "btn btn-primary icon-btn", fn: () => { incomingOpen = false; answerCall(e.id, true); } }]
        : []),
    ],
    bulk: () => declineCall(e.id),
  }));
  const open = (id) => () => { closeHistory(false); selectCall(id); setView("focus"); };
  const xfer = transferNotices(open);
  items.push(...xfer.decisions.filter((d) => !d.stage && !d.row));   // (on the call: its bar, or its lamp)
  // A call you're placing over another: Cancel (cancelled, it just goes: you know why).
  const placing = [...entries.values()].filter((x) => x.pending && !x.cancelled && x.h.call !== "ended").sort((a, b) => Number(a.id) - Number(b.id));
  for (const e of placing) {
    items.push({
      key: `out-${e.id}`, icon: ICON.phone, who: nameOf(e), whoTitle: e.h.remote, what: "Calling…", tone: "muted",
      actions: [{ label: "Cancel", cls: "btn btn-danger", fn: () => { post({ type: "hangup", id: e.id }); e.cancelled = true; render(); } }],
    });
  }
  items.push(...xfer.outcomes.filter((o) => !o.row && !o.stage).map((o) => ({ ...o, outcome: true })));
  for (const o of outcomes) {
    if (o.head || o.row || o.note != null || o.call != null) continue;   // in the call's bar, or its row in the calls panel; the call's bar (renderHeadEnded); in Grid, floating over its top
    const live = o.callId && entries.get(o.callId)?.h.call === "connected";
    const saved = o.diagFor && document.body.classList.contains("diag") ? savedFor(o.diagFor) : null;
    items.push({
      key: o.key, icon: o.icon, who: o.who, whoTitle: o.whoTitle, onWho: live ? open(o.callId) : null, what: o.what, title: o.title, tone: o.tone,
      outcome: true, bar: !!o.head, until: o.until,
      actions: [
        ...(saved ? [{ label: "Diagnostics", title: "Open this call's saved diagnostics", cls: "btn", fn: () => openSnapshot(saved.entryId, saved.name) }] : []),
        ...(o.action ? [{ label: o.action.label, title: o.action.title, cls: "btn", fn: o.action.fn }] : []),
      ],
      dismiss: () => dropOutcome(o.key), bulk: () => dropOutcome(o.key),
    });
  }
  return items;
}

// The buttons on a notice, reused from one render to the next (it runs every second while one
// is waiting), so the one under the pointer or with focus stays put. × goes last.
function syncActions(span, it) {
  const acts = [...it.actions, ...(it.dismiss ? [{ icon: ICON.close, title: "Dismiss", cls: "incoming-x", fn: it.dismiss }] : [])];
  while (span.children.length > acts.length) span.lastElementChild.remove();
  acts.forEach((a, i) => {
    let b = span.children[i];
    if (!b) { b = document.createElement("button"); b.type = "button"; span.append(b); }
    if (b.className !== a.cls) b.className = a.cls;
    if (a.icon) {
      if (b.dataset.icon !== a.title) { b.innerHTML = a.icon; b.dataset.icon = a.title; }
      b.setAttribute("aria-label", a.title);
    } else {
      if (b.textContent !== a.label || b.dataset.icon) { b.textContent = a.label; delete b.dataset.icon; }
      b.removeAttribute("aria-label");
    }
    b.title = a.title ?? "";
    b.onclick = a.fn;
  });
}
// One notice into its parts (the top one's, or a row's).
function fillNotice(p, it, many) {
  if (p.icon.dataset.key !== it.key) { p.icon.innerHTML = it.icon ?? ""; p.icon.dataset.key = it.key; }
  p.who.textContent = it.who;
  p.who.title = it.whoTitle ?? "";
  p.who.onclick = it.onWho ?? null;
  p.who.classList.toggle("static", !it.onWho);
  // The ringing call in the answer view, picked, is marked (its name in the accent colour).
  const shown = it.ringId != null && it.ringId === selectedId && !ringingUnpicked();
  p.who.classList.toggle("shown", shown);
  if (shown) p.who.setAttribute("aria-current", "true"); else p.who.removeAttribute("aria-current");
  p.what.textContent = typeof it.what === "function" ? it.what(many) : it.what;
  p.what.title = it.title ?? "";
  p.what.dataset.tone = it.tone ?? "";
  syncActions(p.acts, it);
}

// A call that ended on you, in the bar at the top of the stage where the call's padlock, name
// and timer are: at its right over the call you're back on, or the bar on its own (Home, or a
// call's card). The latest one; × closes it, and it goes by itself as the notices' outcomes do.
// Going, it fades out over HEAD_CLOSE_MS; the bar on its own (over Home) closes up as it does,
// Home sliding up under it, rather than jumping.
const HEAD_CLOSE_MS = 500;
let headClosing = null;   // the timer that hides it once it's faded
function renderHeadEnded() {
  // The call on the stage being asked to transfer you: asked here, in its bar, with
  // Decline and Accept, until it's answered (or the host lets it go). Before any outcome.
  // Then how a transfer on it went (until it's closed, or the host clears it), then the latest outcome.
  const xn = !inGrid() && sel()?.h.call === "connected" ? transferNotices(() => () => {}) : null;
  const ask = xn?.decisions.find((d) => d.stage) ?? null;
  // A head outcome is its call's: shown while that call is on the stage, or over
  // Home once it's gone; not over another call you've switched to.
  const ours = (x) => selectedId == null || (x.callId ?? x.diagFor) === selectedId;
  const o = ask ?? xn?.outcomes.find((x) => x.stage) ?? outcomes.findLast((x) => (x.head && ours(x)) || (x.call != null && x.call === selectedId && !inGrid()));
  const box = $("headEnded"), info = $("info"), stage = $("stage"), connected = !inGrid() && sel()?.h.call === "connected";
  if (!o && !box.hidden) {
    if (!headClosing) {
      box.classList.add("closing");
      if (info.classList.contains("ended-only") && !connected) { info.classList.add("closing"); stage.classList.add("head-closing"); }
      // Over a call, the call's details come back as it goes.
      if (info.classList.contains("covered")) { info.classList.add("uncovering"); info.style.setProperty("--cover", "0"); }
      headClosing = setTimeout(() => {
        headClosing = null;
        box.hidden = true;
        box.classList.remove("closing");
        info.classList.remove("closing", "ended-only", "covered", "uncovering");
        info.style.removeProperty("--cover");
        stage.classList.remove("head-closing");
        render();
      }, HEAD_CLOSE_MS);
    }
    // Closing: the bar stays while it closes up (render() has just hidden it, and dropped the
    // stage's head, which is what closes it up).
    if (info.classList.contains("ended-only") && !connected) { info.hidden = false; stage.classList.remove("head"); }
    return;
  }
  if (o && headClosing) {
    clearTimeout(headClosing);
    headClosing = null;
    box.classList.remove("closing");
    info.classList.remove("closing", "uncovering");
    stage.classList.remove("head-closing");
  }
  box.hidden = !o;
  info.classList.toggle("ended-only", !!o && !connected);
  // Over a call it's where it always is, at the left, over the call's details (they fade out as
  // it comes and back as it fades): × if you want them back sooner.
  info.classList.toggle("covered", !!o && connected);
  if (!o) info.style.removeProperty("--cover");
  if (!connected) info.hidden = !o;
  stage.classList.toggle("head", connected || !!o);
  if (!o) return;
  if (box.dataset.key !== o.key) { $("headEndedIcon").innerHTML = o.icon ?? ""; box.dataset.key = o.key; }
  $("headEndedText").textContent = o.text ?? `${o.who} · ${o.what}`;
  box.title = o.title || o.whoTitle || "";
  box.dataset.tone = ask ? "ask" : o.tone ?? "";
  $("headEndedX").onclick = o.dismiss ?? (() => dropOutcome(o.key));
  $("headEndedX").hidden = !!ask;
  // Its buttons: a transfer's ask's, or an outcome's one (network input's Keep my microphone).
  const buttons = ask ? ask.actions : o.action ? [{ label: o.action.label, title: o.action.title, cls: "btn", fn: o.action.fn }] : null;
  let acts = box.querySelector(".head-ask");
  if (buttons && !acts) { acts = Object.assign(document.createElement("span"), { className: "head-ask" }); box.insertBefore(acts, $("headEndedX")); }
  if (acts) {
    acts.hidden = !buttons;
    if (buttons && acts.dataset.key !== o.key) {
      acts.dataset.key = o.key;
      acts.replaceChildren(...buttons.map((a) => {
        const b = Object.assign(document.createElement("button"), { type: "button", className: a.cls, textContent: a.label, title: a.title ?? "" });
        b.onclick = (ev) => { ev.stopPropagation(); a.fn(); };
        return b;
      }));
    }
    if (!buttons) delete acts.dataset.key;
  }
  fadeHeadEnded();
  const saved = o.diagFor && document.body.classList.contains("diag") ? savedFor(o.diagFor) : null;
  $("headEndedDiag").hidden = !saved;
  $("headEndedDiag").title = saved ? "Open this call's saved diagnostics" : "";
  $("headEndedDiag").onclick = saved ? () => openSnapshot(saved.entryId, saved.name) : null;
}
// Its fade: full for the first HEAD_MS - HEAD_FADE_MS, then down to nothing as its time runs out;
// full again while the pointer's on it (its clock stopped), and while you're away (so is that).
function fadeHeadEnded() {
  const box = $("headEnded");
  if (headClosing) return;
  const o = box.hidden ? null : outcomes.find((x) => x.key === box.dataset.key);
  const left = o?.until ? o.until - Date.now() : HEAD_FADE_MS;
  box.style.opacity = !o?.until || noticesHeldAt != null || wasAway ? "" : String(Math.max(0, Math.min(1, left / HEAD_FADE_MS)));
  // The call's details under it, the other way.
  $("info").style.setProperty("--cover", box.style.opacity || "1");
}
$("headEndedX").innerHTML = ICON.close;

const noticeRows = new Map();   // key -> { li, icon, who, what, acts }
function renderNotices() {
  renderHeadEnded();
  const items = noticeItems();
  const el = $("incoming");
  el.hidden = !items.length;
  const top = items[0], rest = items.slice(1), many = rest.length > 0;
  // Over a call, in the middle of the stage; over a ringing call's card (or Home), at the top.
  // What just happened (an outcome on top) is in the middle, wherever, over the stage dulled;
  // a click on the dulled stage closes it.
  // A call that ended on you is in the bar, where a call ringing in would be: no dulled stage.
  const outcome = !!top?.outcome && !top.bar;
  // The one event from another call that takes the middle of the stage: a call ringing
  // in, over a call you're on (or Grid), bigger and pulsing; its row in the calls panel blinks too.
  // Everything else about another call is on that call (its row, its tile).
  const ringIn = top?.ringId != null && !outcome && sel()?.h.call === "connected";
  el.classList.toggle("mid", outcome || ringIn);
  el.classList.toggle("ring", ringIn);
  el.classList.toggle("outcome", outcome);
  el.classList.toggle("timed", !!top?.until);
  const scrim = $("noticeScrim");
  scrim.hidden = !outcome;
  scrim.onclick = outcome && top.dismiss ? top.dismiss : null;
  // The line running down along the foot of one that goes by itself (held still while the
  // pointer's on it, as its clock is).
  const drain = $("incomingDrain");
  drain.hidden = !top?.until;
  if (top?.until && noticesHeldAt == null && drain.dataset.key !== `${top.key}@${top.until}`) {
    drain.dataset.key = `${top.key}@${top.until}`;
    const left = Math.max(0, top.until - Date.now());
    drain.style.animation = "none";
    drain.style.setProperty("--from", String(left / OUTCOME_MS));
    void drain.offsetWidth;
    drain.style.animation = `drain ${left}ms linear forwards`;
  }
  if (!many) incomingOpen = false;
  el.classList.toggle("open", incomingOpen);
  if (top) fillNotice({ icon: $("incomingIcon"), who: $("incomingWho"), what: $("incomingWhat"), acts: $("incomingActions") }, top, many);

  const more = $("incomingMore");
  more.hidden = !many;
  more.textContent = `+${rest.length} more`;
  more.setAttribute("aria-expanded", String(incomingOpen));
  more.title = incomingOpen ? "Hide the others" : `${rest.length} more waiting: show ${rest.length > 1 ? "them" : "it"}`;
  $("incomingFoot").hidden = !many || !items.some((it) => it.bulk);

  // The list's rows are kept from one render to the next (they're redrawn every second while
  // it's open, for the waiting times), so a row under the pointer or with focus stays put.
  const list = $("incomingList");
  list.hidden = !incomingOpen;
  const keys = new Set(rest.map((r) => r.key));
  for (const [key, row] of noticeRows) if (!keys.has(key)) { row.li.remove(); noticeRows.delete(key); }
  rest.forEach((it, i) => {
    let row = noticeRows.get(it.key);
    if (!row) {
      const mk = (tag, cls) => Object.assign(document.createElement(tag), { className: cls });
      row = { li: mk("li", "incoming-row"), icon: mk("span", "incoming-icon"), who: mk("button", "incoming-who"), what: mk("span", "incoming-what"), acts: mk("span", "incoming-actions") };
      row.who.type = "button";
      row.icon.setAttribute("aria-hidden", "true");
      row.li.append(row.icon, row.who, row.what, row.acts);
      noticeRows.set(it.key, row);
    }
    if (list.children[i] !== row.li) list.insertBefore(row.li, list.children[i] ?? null);
    fillNotice(row, it, true);
  });
}
$("incomingMore").onclick = () => { incomingOpen = !incomingOpen; renderNotices(); };
$("incomingDismissAll").title = "Decline the calls and transfers waiting and clear the rest: stay on the call you're on";
$("incomingDismissAll").onclick = () => {
  const items = noticeItems().filter((it) => it.bulk);
  log(`dismiss all: ${items.map((it) => it.key).join(", ")}`);
  incomingOpen = false;
  for (const it of items) it.bulk();
  render();
};
$("incoming").addEventListener("keydown", (ev) => {
  if (ev.key === "Escape" && incomingOpen) { ev.stopPropagation(); incomingOpen = false; renderNotices(); $("incomingMore").focus(); }
});

// The grid's tiles, kept from one render to the next (each holds its call's <video>, which
// mustn't be pulled out and put back every second), and the Focus | Grid switch.
export const tiles = new Map();   // call id -> { root, feed, avatar, time, name, status, media, held, heldText, resume }
function makeTile(e) {
  const el = (tag, cls) => Object.assign(document.createElement(tag), { className: cls });
  const t = { root: el("div", "tile"), feed: el("div", "tile-feed"), avatar: el("span", "avatar tile-avatar"), time: el("span", "tile-time"),
    name: el("span", "tile-name"), status: el("span", "tile-status"), media: el("span", "call-sends"), viz: el("canvas", "tile-viz"),
    self: Object.assign(el("video", "tile-self"), { autoplay: true, playsInline: true, muted: true, hidden: true }),
    held: el("div", "held-note"), heldText: el("span", ""), resume: el("button", "btn"),
    // How a transfer on the call went: the pill the call's bar has in Focus (renderHeadEnded), at
    // the top of the tile, with × to close it.
    alert: el("span", "head-ended tile-alert"), alertIcon: el("span", "head-ended-icon"), alertText: el("span", "head-ended-text"),
    alertX: el("button", "head-ended-x") };
  t.root.dataset.call = e.id;
  t.root.tabIndex = 0;
  t.root.setAttribute("role", "button");
  // (A tile that's staying after its call ended on you: a click closes it.)
  t.root.onclick = () => t.root.classList.contains("gone") ? dropOutcome(`end-${e.id}`) : focusCall(e.id);
  t.root.onkeydown = (ev) => { if (ev.target === t.root && (ev.key === "Enter" || ev.key === " ")) { ev.preventDefault(); focusCall(e.id); } };
  t.avatar.setAttribute("aria-hidden", "true");
  const text = el("span", "tile-text");
  text.append(t.name, t.status);
  const meta = el("div", "tile-meta");
  meta.append(text, t.media);
  // On hold: the same note as on the stage in Focus, over the middle of the tile. Resume takes
  // it off hold and selects it, so it has the audio, without leaving the grid.
  t.held.hidden = true;
  t.resume.type = "button";
  t.resume.innerHTML = `${ICON.play}<span>Resume</span>`;
  t.resume.onclick = (ev) => { ev.stopPropagation(); selectCall(e.id); goLive(e, true); };
  t.held.append(t.heldText, t.resume);
  t.alert.hidden = true;
  t.alert.setAttribute("role", "status");
  t.alertX.type = "button";
  t.alertX.title = "Dismiss";
  t.alertX.setAttribute("aria-label", "Dismiss");
  t.alertX.innerHTML = ICON.close;
  t.alert.append(t.alertIcon, t.alertText, t.alertX);
  t.feed.append(t.avatar, t.viz, t.self, t.time, t.held, t.alert);
  t.root.append(t.feed, meta);
  return t;
}

function renderGrid(grid) {
  const stage = $("stage"), box = $("tiles");
  stage.classList.toggle("grid", grid);
  box.hidden = !grid;
  $("controls").classList.toggle("grid", grid);

  const shown = grid ? gridCalls() : [];
  // A call that's just ended on you keeps its tile, where it was, dulled, saying so,
  // until its row goes (ROW_MS): then it fades and the grid closes up.
  const gone = grid ? goneTiles().filter((o) => !shown.some((e) => e.id === o.row.id)) : [];
  const ids = new Set([...shown.map((e) => e.id), ...gone.map((o) => o.row.id)]);
  // How a transfer on a call went (done, failed, cancelled, declined): on its tile,
  // as on its row in the calls panel (calllist.js noteRow), with × to close it.
  const xn = grid ? transferNotices(() => () => {}) : { outcomes: [], decisions: [] };
  // And one about a call (network input's): on its tile.
  const about = grid ? outcomes.filter((o) => o.call != null).map((o) => ({ ...o, row: o.call, dismiss: () => dropOutcome(o.key) })) : [];
  const notes = new Map([...(grid ? callNotes() : []), ...about, ...xn.outcomes.filter((o) => o.row)].map((o) => [String(o.row), o]));
  // A transfer you're asked to take: the tile blinks; a click switches to the call,
  // where its bar asks.
  const asks = new Map(xn.decisions.filter((d) => d.row).map((d) => [String(d.row), d]));
  box.style.setProperty("--cols", stage.clientWidth < 560 ? 1 : ids.size > 4 ? 3 : 2);
  // Calls leaving the grid (or all of them, back in Focus): their <video> goes back on the stage.
  for (const [id, t] of tiles) {
    if (ids.has(id)) continue;
    const e = entries.get(id);
    if (e && e.el.parentElement !== stage) {
      stage.insertBefore(e.el, $("card"));
      if (e.el.srcObject && e.el.paused) e.el.play().catch(() => {});
    }
    t.root.remove();
    tiles.delete(id);
  }
  shown.forEach((e, i) => {
    let t = tiles.get(e.id);
    if (!t) { t = makeTile(e); tiles.set(e.id, t); }
    if (e.el.parentElement !== t.feed) {
      t.feed.prepend(e.el);
      if (e.el.srcObject && e.el.paused) e.el.play().catch(() => {});
    }
    const at = gone.length ? [...ids].map(Number).sort((a, b) => a - b).indexOf(Number(e.id)) : i;
    if (box.children[at] !== t.root) box.insertBefore(t.root, box.children[at] ?? null);
    const c = callStatus(e);
    const name = nameOf(e);
    const m = e.m;
    // What Focus would show: their video while it's arriving (on hold too: with music on hold
    // it keeps coming), and on an audio call the bars.
    const video = !!m?.hasVideo && (m.native || performance.now() - m.lastFrameAt < NO_FRAMES_MS);
    const audio = !!m && !m.hasVideo && c.status === "connected";
    const ask = asks.get(String(e.id));
    const note = ask ? null : notes.get(String(e.id));
    t.root.className = `tile ${c.status}${video ? " video" : ""}${audio ? " audio" : ""}${e.id === selectedId ? " sel" : ""}${c.muted ? " muted" : ""}${c.held ? " held" : ""}${c.long ? " long" : ""}${note ? ` noted${note.tone === "bad" ? " bad" : ""}` : ""}${ask ? " asking" : ""}`;
    t.root.title = [e.h.remote || name, c.statusText, i < 8 ? `${i + 1} opens it` : "Open this call"].join(" · ");
    t.root.setAttribute("aria-label", `${name}, ${c.statusText}`);
    setInitial(t.avatar, name, e.h.remote);
    t.name.textContent = name;
    const tc = contactFor(e.h.remote);
    if (tc) t.name.append(contactMarkEl(tc.name));
    t.status.textContent = ask ? `Transfer request · to ${ask.what.replace(/^wants to transfer you to /, "")}` : c.statusText;
    if (note) t.root.title = [note.title || note.what, "click to open this call"].join(" · ");
    if (ask) t.root.title = [`${ask.who} ${ask.what}`, "click to switch to this call and answer"].join(" · ");
    // The note: at the top of the tile, as the call's bar has it in Focus.
    t.alert.hidden = !note;
    if (note) {
      if (t.alert.dataset.key !== note.key) { t.alertIcon.innerHTML = note.icon ?? ""; t.alert.dataset.key = note.key; }
      t.alertText.textContent = note.what;
      t.alert.title = note.title || note.what;
      t.alert.dataset.tone = note.tone ?? "";
      t.alertX.onclick = (ev) => { ev.stopPropagation(); note.dismiss(); };
    } else delete t.alert.dataset.key;
    t.time.textContent = c.since ? fmtElapsed(Date.now() - c.since) : "";
    const media = sendsHtml(c);
    if (t.media.innerHTML !== media) t.media.innerHTML = media;
    // The self view, as in Focus: on a video call, what this call sends them (your camera, your
    // initial while it's off, the "On hold" card while it's held), small in the corner. Self
    // view off hides it here too.
    const self = selfViewOn && m?.videoSender && c.status === "connected" ? videoToSend(e) : null;
    if ((t.self.srcObject?.getVideoTracks()[0] ?? null) !== self) t.self.srcObject = self ? new MediaStream([self]) : null;
    t.self.hidden = !self;
    t.self.classList.toggle("mirror", !!self && self === localTrack("video") && !isTestTrack(self));
    t.held.hidden = !(m && c.status === "connected" && (c.held || e.h.heldByThem));
    if (!t.held.hidden) {
      t.heldText.textContent = c.held ? c.statusText : `${name} put you on hold`;
      t.held.classList.toggle("long", c.long);
      t.resume.hidden = !c.held;
    }
  });
  for (const o of gone) {
    const t = tiles.get(o.row.id);
    const at = [...ids].map(Number).sort((a, b) => a - b).indexOf(Number(o.row.id));
    if (box.children[at] !== t.root) box.insertBefore(t.root, box.children[at] ?? null);
    const cls = `tile gone${o.tone === "bad" ? " bad" : ""}`;
    if (t.root.className !== cls) t.root.className = cls;
    t.root.title = [o.whoTitle, o.what, "click to close"].filter(Boolean).join(" · ");
    t.root.setAttribute("aria-label", `${o.who}, ${o.what}`);
    t.status.textContent = o.what;
    t.time.textContent = "";
    t.media.innerHTML = "";
    t.held.hidden = true;
    t.self.hidden = true;
  }
  if (grid) startTiles();
}
initCallList();

// ---- Controls ----

// Call (and Enter) places an audio call, Video call (and Ctrl+Enter) a video call.
$("dialForm").addEventListener("submit", (e) => {
  e.preventDefault();
  callFromField(enterVideo);
});
$("videoCallBtn").onclick = () => callFromField(true);
$("address").addEventListener("keydown", (e) => {
  if (e.key !== "Enter" || !(e.ctrlKey || e.metaKey) || e.altKey) return;
  e.preventDefault();
  if (!$("videoCallBtn").disabled && !$("videoCallBtn").hidden) callFromField(true);
});
function callFromField(video) {
  dial.close();
  const typed = $("address").value.trim();
  // A contact's address (typed, pasted, or picked from the list or the Contacts tab) calls from
  // the contact's account; a recent call picked from the list, from the account that call used.
  // A row picked (and not edited since) shows in the field as its user part: it calls its address.
  const pick = dial.pick && (sameUri(dial.pick.uri, typed) || fieldText(dial.pick.uri) === typed) ? dial.pick : null;
  dial.pick = null;
  const address = pick ? pick.uri : typed;
  const c = contactFor(pick ? pick.uri : fieldUri(typed));
  placeCall(address, c ? c.account : pick?.account, c?.name, video);
}
// A call answered (ours, or theirs to one we placed) empties the address bar, so it's ready for
// the next one; not while you're in it typing something else (another address, say).
let lastDialled = "";
function clearAddressOnAnswer(e) {
  const input = $("address");
  const text = input.value.trim();
  if (!text) return;
  if (document.activeElement === input && text !== lastDialled && !sameUri(text, lastDialled) && !sameUri(fieldUri(text), e.h.remote)) return;
  input.value = "";
  dial.pick = null;
  dial.close();
  log(`call ${e.id} answered: address bar cleared`);
  render();
}

// Call or Video call (video), from the dial bar, Home or History. account: the one to call from (a contact's, or the one that
// call was on): Call from switches to it first, so it shows what's used, unless it's been removed
// or disabled, when the call goes from Call from's account and a note says so. A contact's media
// (desktop only: contacts.js) goes with the call, so the host offers just that. People closes, so
// the stage shows how the call's going.
let placedVideo = false;   // the last call you placed: Video call (the host doesn't say), for its card
// test: Test the connection (docs/bandwidth-test.md): a connection test call, no camera.
export function placeCall(address, account = null, who = null, video = false, test = false) {
  if (!address) return;
  const blocked = callBlocked();
  if (blocked) { log(`not calling ${address}: ${blocked}`); return; }
  closeHistory(false);
  dialDone();   // placing it is done, and Your devices' tests stop: the call takes the devices
  markSeen();   // missed calls count as seen once you next place a call
  renderSide();
  lastDialled = address;
  account = account ? useAccount(account, who) : null;
  // The microphone isn't opened yet: only once they answer (onPhase), so nothing's open, and the
  // indicator shows nothing, while it rings.
  // A new call holds the one you're on, now that you've pressed Call (the new one goes on the
  // stage when the host reports it).
  holdOthers(null);
  const media = (contactFor(address) ?? contactFor(fieldUri(address)))?.media;
  placedVideo = !test && state.videoAllowed !== false && video;
  post({ type: "dial", address, video: placedVideo, ...(account ? { account } : {}), ...(media ? { media } : {}), ...(test ? { test: true } : {}) });
  // If the call never starts (a bad address, say), don't leave the microphone open.
  setTimeout(() => { if (!liveEntries().length) closeMic(); }, 5000);
}
initAddress2();

let lastPhase = null;  // the call phase at the last render, to focus Answer once when ringing starts
let lastSelected = null;   // and the call that was on the stage

// The Answer buttons, kept from one render to the next.
const answerBtn = Object.assign(document.createElement("button"), { type: "button", className: "btn btn-primary answer-btn" });
const answerVideoBtn = Object.assign(document.createElement("button"), { type: "button", className: "btn btn-primary answer-btn" });
answerBtn.onclick = () => answerCall(selectedId, false);
answerVideoBtn.onclick = () => answerCall(selectedId, true);
function setBtn(el, icon, text) {
  const html = `${icon}<span>${text}</span>`;
  if (el.innerHTML !== html) el.innerHTML = html;
}

async function refreshCameras() {
  try {
    const list = await navigator.mediaDevices.enumerateDevices();
    hasMic = list.some((d) => d.kind === "audioinput");
  } catch { /* keep the old list */ }
  render();
}
navigator.mediaDevices.addEventListener?.("devicechange", refreshCameras);
initMenus();
let lossLoaded = false;   // the host's starting values (--loss-audio, --loss-video), taken from the first state
initDiagnostics();
initStreams();
initConnection();
initLadder();

$("hangupBtn").onclick = () => post({ type: "hangup", id: selectedId });
$("holdBtn").onclick = () => { const e = sel(); if (e && holdState(e)) goLive(e, true); else holdCall(e, true); };
$("heldCancel").onclick = () => cancelTransfer(selectedId);
$("heldClose").innerHTML = ICON.close;
$("heldClose").onclick = () => { const e = sel(), xs = transferState(e); if (xs) { e.xferClosed = xs.key; render(); } };
// Mute: the selected call's microphone, for that call only. Not in privacy mode: only its own
// button turns that off.
function toggleMute() {
  const e = sel();
  if (!e?.m || privacy) return;
  e.m.muted = !e.m.muted;
  log(`call ${e.id}: ${e.m.muted ? "muted" : "unmuted"}`);
  render();
}
$("muteBtn").onclick = toggleMute;

// Privacy mode (Shift+M), like a browser's private window, and a hard off: on, the microphone and
// camera close, every call gets silence and on video your camera-off card, and calls you place or
// answer start that way too. Mute, the camera button and Your devices' tests are disabled until
// it's off, so nothing else can turn it off. Off again, each call goes back to how it was (one
// that started while it was on, unmuted with its camera off: it never turns a camera on unasked)
// and the microphone opens again for them. Never remembered.
export function togglePrivacy() {
  if (privacy) {
    const was = privacy.calls;
    privacy = null;
    for (const e of entries.values()) {
      if (!e.m) continue;
      const w = was.get(e.id) ?? { muted: false, camOn: false };
      e.m.muted = w.muted;
      if (w.camOn && !e.m.camOn && e.m.videoSender) setCamera(true, e);
    }
    if (liveEntries().length) {
      openMic().then((track) => {
        // The audio view's bars follow the new microphone (syncAudio puts it on the live call).
        if (micToSend()) for (const e of entries.values()) if (e.m) { e.m.localAnalyser?.source?.disconnect(); e.m.localAnalyser = analyserFor(micToSend()); }
        render();
      });
    }
    log("privacy off: calls back as they were");
  } else {
    privacy = { calls: new Map() };
    for (const e of entries.values()) {
      if (!e.m) continue;
      privacy.calls.set(e.id, { muted: e.m.muted, camOn: e.m.camOn });
      e.m.muted = true;
      if (e.m.camOn && e.m.videoSender) setCamera(false, e);
    }
    stopTests();
    closeMic();
    log("privacy on: microphone and camera closed; calls get silence and your camera-off card");
  }
  syncCamera();
  render();
}
// The button: the incognito icon alone while it's off; on, a dark chip with the icon and
// "Privacy mode", as a browser marks a private window. One click turns it on or off: nothing is
// lost either way, since off puts every call back as it was.
{
  const btn = $("privacyBtn");
  btn.innerHTML = `${ICON.incognito}<span class="privacy-text">Privacy mode</span>`;
  btn.onclick = togglePrivacy;
}
function renderPrivacy() {
  const btn = $("privacyBtn"), on = !!privacy;
  btn.classList.toggle("on", on);
  btn.setAttribute("aria-pressed", String(on));
  btn.title = on
    ? "Privacy mode is on: your microphone and camera are closed on every call, new calls too (they get silence and your camera-off card). Click to turn it off (Shift+M)"
    : "Privacy mode: close your microphone and camera on every call, new calls too, until you turn it off (Shift+M)";
}

// Keys for calls (not while typing, or with a menu or dialog open): 1–8 put that call in the
// list on the stage (1 is the top, the oldest; from the grid, in Focus), A answers the caller who has
// waited longest, M mutes the selected call, Shift+M is privacy mode (microphone and camera closed),
// H holds or resumes (M and H not in the grid), G switches Focus and Grid, and Esc leaves an
// ended call's card: for the call you're on, or with none, Home.
document.addEventListener("keydown", (ev) => {
  if (ev.ctrlKey || ev.altKey || ev.metaKey || openMenu) return;
  // Typing doesn't count, except Esc in the empty address (where a call that ends leaves you).
  const emptyAddress = ev.target.id === "address" && !ev.target.value && ev.key === "Escape";
  if (ev.target.closest?.("input, textarea, select, [contenteditable], dialog") && !emptyAddress) return;
  if (!$("accounts").hidden || !$("historyView").hidden) return;
  const key = ev.key.toLowerCase();
  if (/^[1-8]$/.test(ev.key) && !ev.shiftKey) {
    const e = listed()[Number(ev.key) - 1];
    if (!e) return;
    ev.preventDefault();
    focusCall(e.id);
  } else if (key === "a" && !ev.shiftKey) {
    const e = [...entries.values()].filter((x) => x.h.call === "ringing").sort((x, y) => Number(x.id) - Number(y.id))[0];
    if (!e) return;
    ev.preventDefault();
    answerCall(e.id);
  } else if (key === "m") {
    // Like the buttons, M and H act in Focus view only, where it's clear which call they're for.
    if (ev.shiftKey) { ev.preventDefault(); togglePrivacy(); }
    else if (!$("muteBtn").disabled && !inGrid()) { ev.preventDefault(); toggleMute(); }
  } else if (key === "h" && !ev.shiftKey) {
    if ($("holdBtn").disabled || inGrid()) return;
    ev.preventDefault();
    $("holdBtn").click();
  } else if (key === "g" && !ev.shiftKey) {
    ev.preventDefault();
    setView(view === "grid" ? "focus" : "grid");
  } else if (ev.key === "Escape" && state.call === "ended" && !textOpen) {
    ev.preventDefault();
    if (otherLive()) selectCall(otherLive().id);
    else closeEnded(sel());   // Close: Home
  }
});
// The camera button: on a video call, your camera on or off for that call; on an audio call, Add
// video. Nothing before a call, nor in privacy mode.
$("camBtn").onclick = () => {
  if (!call || privacy) return;
  if (call.hasVideo) { setCamera(!call.camOn, sel()); return; }
  sel().addingVideo = true;
  post({ type: "add-video", id: selectedId });
  log("adding video");
  render();
};
$("privacyNoteOff").onclick = togglePrivacy;
$("privacyNote").insertAdjacentHTML("afterbegin", ICON.incognito);

chrome.webview.addEventListener("message", async (e) => {
  const msg = e.data;
  try {
    const e = msg.id != null ? entries.get(msg.id) : null;
    if (msg.type === "state") {
      onState(msg);
      noteStreamCalls(msg.calls ?? []);
      // A call's saved diagnostics give way to a call that's going.
      if (snap && (msg.calls ?? []).some((c) => c.call !== "ended")) closeSnapshot();
      takeAccounts(msg);        // before render(): Home's accounts and registrations are this message's
      if (!lossLoaded) {
        lossLoaded = true;
        $("lossAudio").value = msg.lossAudio ?? 0;
        $("lossVideo").value = msg.lossVideo ?? 0;
        showLoss();
      }
      render();
      onAccountsState(state);   // with the selected call's phase as state.call
      onHistoryState(state);
    }
    else if (msg.type === "account-saved" || msg.type === "account-error") onAccountMessage(msg);
    else if (msg.type === "history") onHistoryMessage(msg);
    else if (msg.type === "media-offer") await onMediaOffer(msg.id, msg.sdp, false, !!msg.renegotiate);
    else if (msg.type === "media-request") await onMediaOffer(msg.id, null, !!msg.video, !!msg.renegotiate);
    else if (msg.type === "media-native") onMediaNative(msg.id, !!msg.video);
    else if (msg.type === "native-muted") {
      // Mute from the phone's own call screen (CallKit): the page follows, except in privacy
      // mode, which render() (syncAudio) puts back: only its own button turns that off.
      if (e?.m?.native) {
        e.m.sentMuted = !!msg.muted;   // as the app has it now
        if (!privacy && e.m.muted !== !!msg.muted) {
          e.m.muted = !!msg.muted;
          log(`call ${e.id}: ${e.m.muted ? "muted" : "unmuted"} (the phone's call screen)`);
        }
        render();
      }
    }
    else if (msg.type === "native-levels") onNativeLevels(e, msg);
    else if (msg.type === "native-route") {
      // The iPhone's audio route changed: a headset came or went, or the speaker was chosen here
      // or on the phone's call screen.
      if (nativeRoute && nativeRoute.name !== msg.name) log(`audio now on ${msg.name}`);
      nativeRoute = { name: String(msg.name ?? ""), kind: String(msg.kind ?? "") };
      render();
    }
    else if (msg.type === "media-remote-answer") await onMediaAnswer(msg.id, msg.sdp);
    else if (msg.type === "media-health") { if (e?.m) { e.m.txLost = !!msg.txLost; render(); } }
    else if (msg.type === "quality") onQuality(msg);
    else if (msg.type === "streams") onStreams(msg);
    else if (msg.type === "stream-rates") onStreamRates(msg);
    else if (msg.type === "diag-snapshot") onDiagSnapshot(msg);
    else if (msg.type === "diag-saved") { onDiagSaved(msg); render(); }
    else if (msg.type === "details") { if (e) { e.details = msg; if (e.id === selectedId) { renderDetails(); renderInfoLock(); } } }
    else if (msg.type === "text") onTextReceived(msg.id, msg.text);
    else if (msg.type === "dtmf-in") onDtmfIn(msg.id, msg.digit, msg.via);
    else if (msg.type === "pathtest") { onPathTest(msg); if (msg.id === selectedId) renderPathTest(e, stageMode() === "test" && !inGrid()); }
    else if (msg.type === "pathtest-result") { onPathTestResult(msg); render(); }
    else if (msg.type === "pathtest-note") { onPathTestNote(msg); onPathTestRefused(e, msg.text); render(); }
    else if (msg.type === "video-refused") { if (e) { e.addingVideo = false; e.videoRefused = true; } log("they didn't take video"); onVideoRefused(e); render(); }
    else if (msg.type === "log") log(msg.text, true, !!msg.full);
    else if (msg.type === "contacts") onContacts(msg.contacts);
  } catch (err) {
    log(`${msg.type} failed: ${err.message}`);
  }
});

initAccounts({ post, log });
// Call history (history.js). It and Accounts take turns over the stage; picking a call closes it.
initHistory({
  post, log, shortName,
  call: (uri, account, video = false) => placeCall(uri, account, null, video),
  test: (uri, account) => placeCall(uri, account, null, false, true),
  videoAllowed: () => state.videoAllowed !== false,
  // "Back to …": the call on the stage under the view, if it's still going.
  backTo: () => (isLive(sel()) && !sel().gone ? nameOf(sel()) : null),
  closeAccounts,
  contactFor,
  contactCount,
  mountContacts,
  // Add to contacts / Edit contact on a call: the Contacts tab's form, then back to Recent.
  // A new one's name is the one the row shows (the call's, else one from the address), and its
  // Call from the account that call used.
  editContact: (e) => openContacts(contactFor(e.uri) ?? { name: e.name || shortName(e.uri), uri: e.uri, account: e.account ?? null }, "recent"),
});
$("manageAccounts").addEventListener("click", () => closeHistory(false));

// ---- Settings (settings.js), from the gear in the top bar ----
// A device picked in Your devices: the same as picking from the ▾ menus, except a camera picked
// here never turns the camera on: if it's open (a call, or the preview) it switches, otherwise
// it's the one the call about to start opens. On demand: until the last call ends.
export async function chooseDevice(key, id) {
  if (key === "mic") await pickMic(id);
  else if (key === "speaker") await pickDevice("speaker", id);
  else if (key === "camera") {
    devices.camera = id;
    // The selected call, and any call started while it's on; other calls keep theirs.
    if (sel()?.m) sel().cameraId = id;
    log(`camera: ${id || "system default"}`);
    syncCamera();   // switches if the open camera is now the wrong one
  }
  render();
}
// A default picked in Settings: kept, for every call from now on. With no call going it's what's
// in use too; a call that's on keeps what it has.
async function setDefaultDevice(key, id) {
  // The Default camera list's Camera off: video calls start with your camera-off card.
  const camOff = key === "camera" && id === "cam:off";
  if (key === "camera" && !!prefs.cameraOff !== camOff) {
    savePref("cameraOff", camOff);
    log(`default camera: ${camOff ? "off (your camera-off card)" : "on"}`);
    if (!liveEntries().length) setStartCamera(!camOff && params.get("camera") !== "off");
  }
  if (camOff) { render(); return; }
  defaults[key] = id;
  saveDefaults();
  log(`default ${key}: ${id || "system default"}`);
  if (!liveEntries().length) await chooseDevice(key, id);
  else render();
}
export const settings = initSettings({
  log,
  defaults,
  setDefaultDevice,
  inCall: () => liveEntries().length > 0,
  videoAllowed: () => state.videoAllowed !== false,
  diagnostics: () => !$("devPanel").hidden,
  setDiagnostics,
  netInput: netState,   // network input's state from the host (null in the web build)
  plugins: () => hostState.plugins ?? null,   // plugins (PLUGINS.md), likewise
  network: () => hostState.network ?? null,   // STUN and the relay (NetworkSettings.cs): the apps', not the web build's
  post,
});
initYourDevices();
initHome();
initDnd();           // before "ready", so the host has it before anything rings

render();            // the UI straight away, before the microphone is open
await openDevices();
render();
syncCamera();
refreshCameras();
post({ type: "ready" });
