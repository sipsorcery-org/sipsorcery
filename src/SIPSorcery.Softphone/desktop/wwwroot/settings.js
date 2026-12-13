// Settings: the gear in the top bar opens them, as in the UX prototype (examples/Softphonev2/prototype/web). Only
// the options with something behind them in these apps:
//  - Audio & video: your default devices, the microphone, speaker and camera every call you place
//    or answer starts with. A change for one call is made on demand, from Your devices or the ▾
//    menus on Mute and Camera, and lasts until the last call ends. Nothing else carries from one
//    call to the next: Call or Video call, Answer or Answer with video say whether your camera
//    opens, and Mute and the camera button change only the call they're on.
//  - Appearance: the theme, system, light or dark, and Gravatar pictures for people (avatar.js).
// The self view (Self view, V) and the grid (Grid, G) are kept by their own buttons, so they aren't
// settings. Gravatar is, though it has no button, because it's a choice about what's sent to
// someone else's server.
//  - Network input (desktop only): video and sound from ffmpeg or OBS on this PC, over WHIP, for
//    a call to use in place of your camera and microphone (netinput.js). Turned on here, which
//    starts the host listening; here too are the address and stream key to give the publisher,
//    whether one is sending, and an ffmpeg command line to try it with. It's picked for a call
//    from the ▾ on Camera or Mute, or Your devices, like a device.
//  - Network: WebRTC calls (the desktop and iPhone apps, whose SIP is their own): STUN, on by
//    default with Cloudflare's server, so a WebRTC call behind a router or a mobile network offers
//    the address the internet sees; and a TURN relay at Cloudflare, from the TURN key's ID and API
//    token (the token's kept by the host, encrypted, and never sent back here), with Always relay
//    to test it. Plain RTP calls use neither (NetworkSettings.cs).
//  - Diagnostics: opens the panel F12 opens, handy where a browser keeps F12 for itself.
// Every change applies straight away. They're kept in the page's storage: on the desktop that's
// the WebView2 profile's (--profile), so each profile has its own; on the web, this browser's.
// The prototype's ringtone and saved-transcript options have nothing behind them here yet, so
// they're left out.

import { ffmpegExample, netStatusText } from "./netinput.js";

const KEY = "softphonev2.settings";
// theme: "system", "light" or "dark". view: "focus"
// shows only the selected call; "grid" shows every active call side by side, with two or more.
// gravatar: show Gravatar pictures in place of initials (avatar.js).
export const prefs = { theme: "system", view: "focus", gravatar: true };
try { Object.assign(prefs, JSON.parse(localStorage.getItem(KEY) ?? "{}")); } catch { /* storage unavailable */ }
delete prefs.autoAnswer;   // "Answer calls automatically" was a setting once; --auto-answer is the testing switch
delete prefs.camOn;        // so was "Video call starts with my camera": the button you press says it now

export function savePref(name, value) {
  prefs[name] = value;
  try { localStorage.setItem(KEY, JSON.stringify(prefs)); } catch { /* private window: this visit only */ }
}

function applyTheme() {
  if (prefs.theme === "light" || prefs.theme === "dark") document.documentElement.dataset.theme = prefs.theme;
  else delete document.documentElement.dataset.theme;
}
applyTheme();

// The device lists (Settings and Your devices): "System default" first, then what's plugged in. A
// remembered device that's unplugged stays listed, so you can see it's chosen but gone. Returns
// { opts: [[id, label]], current (the id chosen, "" for the default), named (the browser gave
// names; it doesn't until the page has used a microphone or camera), label (the chosen one's) }.
export const DEVICE_KINDS = { mic: "audioinput", speaker: "audiooutput", camera: "videoinput" };
const DEVICE_WORD = { mic: "Microphone", speaker: "Speaker", camera: "Camera" };
export function deviceOptions(list, key, chosen) {
  const all = list.filter((d) => d.kind === DEVICE_KINDS[key]);
  const sys = all.find((d) => d.deviceId === "default");
  const named = all.filter((d) => d.deviceId && d.deviceId !== "default" && d.deviceId !== "communications");
  const sysName = sys?.label ? sys.label.replace(/^Default\s*-\s*/i, "") : named.length === 1 && named[0].label ? named[0].label : "";
  const opts = [["", sysName ? `System default (${sysName})` : "System default"],
    ...named.map((d, i) => [d.deviceId, d.label || `${DEVICE_WORD[key]} ${i + 1}`])];
  const current = chosen === "default" ? "" : chosen ?? "";
  if (current && !opts.some(([id]) => id === current)) opts.push([current, "Chosen device (not connected)"]);
  const label = current ? opts.find(([id]) => id === current)[1] : sysName || "System default";
  return { opts, current, named: !all.length || named.some((d) => d.label), label, none: !all.length };
}

const GEAR ='<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z"/><circle cx="12" cy="12" r="3"/></svg>';
const CLOSE = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg>';

// The foot of Settings: which build this is. The desktop host sets window.softphoneVersion
// (MainForm): the app's version (the .csproj's <Version>), the SIPSorcery library's and the
// commit it was built from. The browser build has no SIPSorcery in it, so it says what it is, and
// the commit when the page that serves it sets window.softphoneVersion = { commit } (the
// sipsorcery.com portal does, from the commit its image was built with).
function versionText(web) {
  const v = window.softphoneVersion;
  if (!v?.sipsorcery) {
    const what = web ? "Softphone v2, browser build" : "Softphone v2";
    return /^[0-9a-f]{7,40}$/.test(v?.commit ?? "") ? `${what} · build ${v.commit}` : what;
  }
  return `Softphone ${v.app || "v2"} · SIPSorcery ${v.sipsorcery}${v.commit ? ` · build ${v.commit}` : ""}`;
}

// app: what the call page lends Settings (see the end of app.js).
export function initSettings(app) {
  const btn = document.getElementById("settingsBtn");
  const dlg = document.getElementById("settings");
  const web = document.documentElement.dataset.host === "web";
  const ios = document.documentElement.dataset.host === "ios";
  const canPickSpeaker = "setSinkId" in HTMLMediaElement.prototype;
  btn.innerHTML = GEAR;

  dlg.innerHTML = `
    <div class="settings-head">
      <h2 id="settingsTitle">Settings</h2>
      <button type="button" class="icon-btn settings-close" data-act="close" aria-label="Close settings" title="Close (Esc)">${CLOSE}</button>
    </div>
    <div class="settings-body">
      <section class="settings-section" aria-labelledby="setAvHead">
        <h3 id="setAvHead">Audio &amp; video: default devices</h3>
        <p class="settings-note settings-lead">Every call you place or answer starts with these.</p>
        <label class="settings-field"><span>Default microphone</span><select data-device="mic"></select></label>
        <label class="settings-field" ${canPickSpeaker ? "" : "hidden"}><span>Default speaker</span><select data-device="speaker"></select></label>
        <label class="settings-field"><span>Default camera</span><select data-device="camera"></select></label>
        <p class="settings-note" id="setDevNote" hidden></p>
        <p class="settings-note" id="setDevCall" hidden>The call you're on keeps the devices it has.</p>
        <p class="settings-note">To use another device for one call, change it from Your devices, or the ▾ on Mute and Camera during the call. That lasts until the call ends; the next one starts with these again.</p>
      </section>
      <section class="settings-section" aria-labelledby="setNetHead" id="setNet" hidden>
        <h3 id="setNetHead">Network input</h3>
        <label class="check-row"><input type="checkbox" data-net="on">Accept video and sound from ffmpeg or OBS (WHIP)</label>
        <p class="settings-note">Only programs on this PC can send to it. During a call, pick <b>Network input</b> from the ▾ on Camera or Mute: callers then see and hear it in place of your camera and microphone.</p>
        <div class="net-details" id="setNetDetails" hidden>
          <p class="net-status" id="setNetStatus" role="status"></p>
          <label class="settings-field"><span>WHIP address</span><span class="net-copy-row"><input type="text" readonly id="setNetAddr" spellcheck="false"><button type="button" class="btn btn-small" data-net-copy="setNetAddr">Copy</button></span></label>
          <label class="settings-field"><span>Stream key</span><span class="net-copy-row"><input type="text" readonly id="setNetKey" spellcheck="false"><button type="button" class="btn btn-small" data-net-copy="setNetKey">Copy</button><button type="button" class="btn btn-small" data-net="new-key" title="A new key: a publisher using the old one is cut off">New key</button></span></label>
          <div class="settings-field"><span>Try it with ffmpeg: a test pattern and a tune</span><span class="net-copy-row"><textarea readonly id="setNetCmd" rows="4" spellcheck="false"></textarea><button type="button" class="btn btn-small" data-net-copy="setNetCmd">Copy</button></span></div>
        </div>
      </section>
      <section class="settings-section" aria-labelledby="setPlugHead" id="setPlug" hidden>
        <h3 id="setPlugHead">Plugins</h3>
        <label class="check-row"><input type="checkbox" data-plug="on">Let plugins answer calls for me</label>
        <p class="settings-note">A plugin is a program on this PC, such as an answering machine or an AI receptionist, that answers the calls you don't. Only programs you run, signed in as you, can connect, and you're asked here about each one the first time. While a plugin has a call, it's in your calls: take it over whenever you like.</p>
        <div class="net-details" id="setPlugDetails" hidden>
          <p class="net-status" id="setPlugStatus" role="status"></p>
          <div class="plug-asks" id="setPlugAsks"></div>
          <label class="settings-field"><span>Calls I don't answer go to a plugin</span><select data-plug="ring">
            ${[0, 10, 15, 20, 30, 45, 60].map((s) => `<option value="${s}">${s ? `After ${s} seconds` : "Never (only calls I send to it)"}</option>`).join("")}
          </select></label>
          <label class="check-row"><input type="checkbox" data-plug="busy">And calls while Do not disturb is on (they don't ring here)</label>
          <ul class="plug-list" id="setPlugList" aria-label="Plugins allowed"></ul>
          <p class="settings-note" id="setPlugPipe"></p>
        </div>
      </section>
      <section class="settings-section" aria-labelledby="setIceHead" id="setIce" hidden>
        <h3 id="setIceHead">Network: WebRTC calls</h3>
        <label class="check-row"><input type="checkbox" data-ice="stun">Find my public address with STUN</label>
        <p class="settings-note">So a WebRTC call can connect from behind a router or a mobile network: the other end is offered the address the internet sees as well as this ${ios ? "phone" : "PC"}'s own. The STUN server sees only that address.</p>
        <label class="settings-field" id="setStunField"><span>STUN server</span><input type="text" data-ice="stun-server" spellcheck="false" autocomplete="off"></label>
        <p class="settings-note" id="setStunError" data-tone="bad" hidden></p>
        <div id="setTurn" hidden>
          <label class="check-row"><input type="checkbox" data-ice="turn">Relay calls through Cloudflare TURN when there's no direct way</label>
          <div class="net-details" id="setTurnDetails" hidden>
            <p class="net-status" id="setTurnStatus" role="status"></p>
            <label class="settings-field"><span>TURN key ID</span><input type="text" data-ice="key-id" spellcheck="false" autocomplete="off"></label>
            <label class="settings-field"><span>API token</span><input type="password" data-ice="token" spellcheck="false" autocomplete="new-password"></label>
            <p class="settings-note">From Cloudflare's dashboard: Realtime › TURN Server, the key's ID and API token. The token stays on this ${ios ? "phone, encrypted with a key kept in its Keychain" : "PC, encrypted for you"}, and only gets the relay's passwords, which last a day. Relayed calls count towards your Cloudflare TURN usage. ${ios
              ? "On mobile data, calls can need it even when the other end relays: the relay is reached over TCP if UDP gets no answer, and some mobile networks get little UDP through."
              : "One end relaying is often enough, but a phone on mobile data may need its own too: the iPhone app has the same setting."}</p>
            <label class="check-row"><input type="checkbox" data-ice="relay-only">Always relay, to test the relay</label>
          </div>
        </div>
        <p class="settings-note">Only WebRTC calls use STUN and the relay: calls to a contact whose Media is WebRTC, and browser phones. Plain RTP calls, Automatic's first try, go to the addresses in their SDP as before.</p>
      </section>
      <section class="settings-section" aria-labelledby="setThemeHead">
        <h3 id="setThemeHead">Appearance</h3>
        <div class="settings-seg" role="radiogroup" aria-labelledby="setThemeHead">
          ${["system", "light", "dark"].map((t) => `<label><input type="radio" name="theme" value="${t}">${t === "system" ? "System" : t === "light" ? "Light" : "Dark"}</label>`).join("")}
        </div>
        <label class="check-row"><input type="checkbox" data-pref="gravatar">Show Gravatar pictures for people</label>
        <p class="settings-note">In place of their initial: their picture, or a pattern made from their address if they have none. Yours too, on the card sent while your camera is off. It asks gravatar.com, sending a hash of each address shown.</p>
      </section>
      <section class="settings-section" aria-labelledby="setDiagHead">
        <h3 id="setDiagHead">Diagnostics</h3>
        <button type="button" class="btn" id="setDiag"></button>
        <p class="settings-note">${ios ? "The debug log, with call quality and the SIP ladder."
          : `The debug log and simulated network loss, with call quality and the test video sources. F12 opens and closes it too${web ? ", where the browser doesn't keep F12 for its own tools" : ""}.`}</p>
        ${ios ? `<div class="settings-row">
          <button type="button" class="btn" data-host-act="share-log">Share the app's log</button>
          <button type="button" class="btn" data-host-act="bench">Time the audio work</button>
        </div>
        <p class="settings-note">The log is the app's own, from its start: to send with a bug report. Timing runs each piece of a call's audio on its own for a few seconds, between calls, and writes what each took to the log.</p>` : ""}
      </section>
    </div>
    <p class="settings-foot">${versionText(web)}</p>`;

  const q = (sel) => dlg.querySelector(sel);

  async function fillDevices() {
    let list = [];
    try { list = await navigator.mediaDevices.enumerateDevices(); } catch { /* none to show */ }
    let unnamed = false;
    for (const key of Object.keys(DEVICE_KINDS)) {
      const sel = q(`select[data-device="${key}"]`);
      const { opts: devs, current: dev, named } = deviceOptions(list, key, app.defaults[key]);
      // The camera's ends with Camera off: video calls start with your camera-off card.
      const camOff = key === "camera" && app.videoAllowed();
      const opts = camOff ? [...devs, ["cam:off", "Camera off: send my camera-off card"]] : devs;
      const current = camOff && prefs.cameraOff ? "cam:off" : dev;
      if (!named) unnamed = true;
      if (sel.dataset.sig === JSON.stringify(opts) && sel.value === current) continue;   // don't disturb an open list
      const option = ([id, label]) => Object.assign(document.createElement("option"), { value: id, textContent: label });
      if (camOff) {
        const group = (label, items) => { const g = Object.assign(document.createElement("optgroup"), { label }); g.append(...items.map(option)); return g; };
        sel.replaceChildren(group("Cameras", devs), group("Or", [["cam:off", "Camera off: send my camera-off card"]]));
      } else sel.replaceChildren(...opts.map(option));
      sel.value = current;
      sel.dataset.sig = JSON.stringify(opts);
    }
    const note = q("#setDevNote");
    note.hidden = !unnamed;
    note.textContent = "Device names show once a call has used your microphone or camera.";
    q("#setDevCall").hidden = !app.inCall();
  }

  // Network input: shown only where the host has it (the desktop's), filled from its state.
  function fillNet() {
    const n = app.netInput?.();
    q("#setNet").hidden = !n;
    if (!n) return;
    q('[data-net="on"]').checked = !!n.on;
    q("#setNetDetails").hidden = !n.on;
    q("#setNetStatus").textContent = netStatusText();
    q("#setNetStatus").dataset.tone = !n.address ? "bad" : n.session ? "ok" : "";
    q("#setNetAddr").value = n.address ?? "";
    q("#setNetKey").value = n.token ?? "";
    q("#setNetCmd").value = ffmpegExample();
  }

  // Plugins (PLUGINS.md): shown only where the host has them (the desktop's). Plugins asking to
  // answer calls first, with Allow and Don't allow; then the rules, and the plugins allowed, with
  // whether each is running, and Remove.
  function fillPlugins() {
    const p = app.plugins?.();
    q("#setPlug").hidden = !p;
    if (!p) return;
    q('[data-plug="on"]').checked = !!p.on;
    q("#setPlugDetails").hidden = !p.on;
    const running = (p.connected ?? []).filter((c) => c.state === "allowed");
    q("#setPlugStatus").textContent = p.error ? p.error
      : p.answerer ? `${p.answerer} answers calls${running.length > 1 ? ` (then ${running.slice(1).map((c) => c.name).join(", ")})` : ""}.`
      : "No plugin is running. Start one: it connects to the softphone by itself.";
    q("#setPlugStatus").dataset.tone = p.error ? "bad" : p.answerer ? "ok" : "";
    const asks = (p.connected ?? []).filter((c) => c.state === "waiting");
    const asksSig = JSON.stringify(asks);
    if (q("#setPlugAsks").dataset.sig !== asksSig) {
      q("#setPlugAsks").dataset.sig = asksSig;
      q("#setPlugAsks").replaceChildren(...asks.map((c) => {
        const box = Object.assign(document.createElement("div"), { className: "plug-ask" });
        const what = Object.assign(document.createElement("p"), { textContent: `${c.name} wants to answer your calls. It will hear the callers it answers, and talk to them.` });
        if (c.description) what.append(Object.assign(document.createElement("small"), { textContent: c.description }));
        const row = Object.assign(document.createElement("div"), { className: "plug-ask-row" });
        const btn = (cls, text, allow) => Object.assign(document.createElement("button"), { type: "button", className: `btn btn-small ${cls}`, textContent: text, onclick: () => app.post({ type: "plugin-decide", link: c.id, allow }) });
        row.append(btn("btn-primary", "Allow", true), btn("", "Don't allow", false));
        box.append(what, row);
        return box;
      }));
    }
    // (A time not in the list, set by hand in the plugins file, gets an entry of its own, so changing the other setting keeps it.)
    const ring = q('[data-plug="ring"]');
    if (![...ring.options].some((o) => Number(o.value) === p.ringSeconds))
      ring.append(Object.assign(document.createElement("option"), { value: String(p.ringSeconds), textContent: `After ${p.ringSeconds} seconds` }));
    ring.value = String(p.ringSeconds);
    q('[data-plug="busy"]').checked = !!p.whenBusy;
    const listSig = JSON.stringify([p.allowed, running.map((c) => c.name)]);
    if (q("#setPlugList").dataset.sig !== listSig) {
      q("#setPlugList").dataset.sig = listSig;
      q("#setPlugList").replaceChildren(...(p.allowed ?? []).map((name) => {
        const li = document.createElement("li");
        const on = running.some((c) => c.name.toLowerCase() === name.toLowerCase());
        li.append(Object.assign(document.createElement("span"), { textContent: name }),
          Object.assign(document.createElement("small"), { textContent: on ? "Running" : "Not running" }),
          Object.assign(document.createElement("button"), { type: "button", className: "btn btn-small", textContent: "Remove", title: `Stop ${name} answering calls (it's asked about again when it next connects)`, onclick: () => app.post({ type: "plugin-forget", name }) }));
        li.classList.toggle("on", on);
        return li;
      }));
    }
    q("#setPlugPipe").textContent = `Plugins connect to \\\\.\\pipe\\${p.pipe}. Writing one: see PLUGINS.md in the softphone's source.`;
  }

  // Network: shown where the host makes the calls' media sessions (the desktop and the iPhone),
  // the relay part with it. A box being typed in is left be.
  function fillNetwork() {
    const n = app.network?.();
    q("#setIce").hidden = !n;
    if (!n) return;
    q('[data-ice="stun"]').checked = !!n.stun;
    q("#setStunField").hidden = !n.stun;
    const server = q('[data-ice="stun-server"]');
    if (document.activeElement !== server) server.value = n.stunServer ?? "";
    q("#setStunError").hidden = !n.stunError;
    q("#setStunError").textContent = n.stunError ?? "";
    const t = n.turn;
    q("#setTurn").hidden = !t;
    if (!t) return;
    q('[data-ice="turn"]').checked = !!t.on;
    q("#setTurnDetails").hidden = !t.on;
    q("#setTurnStatus").textContent = t.status ?? "";
    q("#setTurnStatus").dataset.tone = t.tone ?? "";
    const key = q('[data-ice="key-id"]');
    if (document.activeElement !== key) key.value = t.keyId ?? "";
    q('[data-ice="token"]').placeholder = t.hasToken ? "Saved: type a new one to change it" : "";
    const only = q('[data-ice="relay-only"]');
    only.checked = !!t.relayOnly || !!t.forced;
    only.disabled = !!t.forced;   // --relay-only: on for this run
  }

  function fill() {
    fillNet();
    fillPlugins();
    fillNetwork();
    q('[data-pref="gravatar"]').checked = prefs.gravatar !== false;
    for (const r of dlg.querySelectorAll('input[name="theme"]')) r.checked = r.value === (prefs.theme || "system");
    q("#setDiag").textContent = app.diagnostics() ? "Close diagnostics" : "Open diagnostics";
    return fillDevices();
  }

  // The device lists are filled first (it's quick), so they don't open empty.
  async function open() {
    await fill();
    if (!dlg.open) dlg.showModal();
    btn.setAttribute("aria-expanded", "true");
    q("select").focus();   // the first setting, as in the prototype, not the close button
  }
  btn.onclick = open;
  dlg.addEventListener("close", () => { btn.setAttribute("aria-expanded", "false"); btn.focus(); });
  q('[data-act="close"]').onclick = () => dlg.close();
  // A click on the backdrop (outside the box) closes it, like the prototype's.
  dlg.addEventListener("click", (e) => { if (e.target === dlg) dlg.close(); });
  // Keys typed here stay here: V, T and the like are the call's shortcuts. (F12 is caught
  // before this, on the way down, and Esc's closing is the dialog's own.)
  dlg.addEventListener("keydown", (e) => e.stopPropagation());
  navigator.mediaDevices?.addEventListener?.("devicechange", () => { if (dlg.open) fillDevices(); });

  dlg.addEventListener("change", async (e) => {
    const t = e.target;
    if (t.dataset.device) {
      await app.setDefaultDevice(t.dataset.device, t.value);
      fillDevices();
    } else if (t.dataset.pref === "gravatar") {
      savePref("gravatar", t.checked);
      document.dispatchEvent(new CustomEvent("gravatar-changed"));
      app.log(`settings: Gravatar pictures ${t.checked ? "on" : "off"}`);
    } else if (t.dataset.net === "on") {
      app.post({ type: "net-input", on: t.checked });
      app.log(`settings: network input ${t.checked ? "on" : "off"}`);
    } else if (t.dataset.plug === "on") {
      app.post({ type: "plugins", on: t.checked });
      app.log(`settings: plugins ${t.checked ? "on" : "off"}`);
    } else if (t.dataset.plug === "ring" || t.dataset.plug === "busy") {
      app.post({ type: "plugin-rules", ringSeconds: Number(q('[data-plug="ring"]').value), whenBusy: q('[data-plug="busy"]').checked });
    } else if (t.dataset.ice === "stun" || t.dataset.ice === "stun-server") {
      // The host checks the server and logs the change; one it can't use comes back as stunError.
      app.post({ type: "network-stun", on: q('[data-ice="stun"]').checked, server: q('[data-ice="stun-server"]').value });
    } else if (t.dataset.ice) {
      // The relay: a token goes once, as it's typed, and the box empties (the host keeps it).
      const token = q('[data-ice="token"]');
      app.post({ type: "network-turn", on: q('[data-ice="turn"]').checked, keyId: q('[data-ice="key-id"]').value,
        token: token.value || null, relayOnly: q('[data-ice="relay-only"]').checked });
      token.value = "";
    } else if (t.name === "theme") {
      savePref("theme", t.value);
      applyTheme();
      app.log(`settings: theme ${t.value}`);
    }
  });

  for (const b of dlg.querySelectorAll("[data-host-act]")) b.onclick = () => app.post({ type: b.dataset.hostAct });
  q("#setDiag").onclick = () => {
    const on = !app.diagnostics();
    dlg.close();
    app.setDiagnostics(on);
  };

  q('[data-net="new-key"]').onclick = () => app.post({ type: "net-new-key" });
  for (const b of dlg.querySelectorAll("[data-net-copy]")) b.onclick = () => app.post({ type: "copy", text: q(`#${b.dataset.netCopy}`).value, secret: b.dataset.netCopy !== "setNetAddr" });

  return { refresh: () => { if (dlg.open) fill(); } };
}
