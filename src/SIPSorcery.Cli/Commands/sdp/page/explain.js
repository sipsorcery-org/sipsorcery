// An SDP in plain English, for the inspector's Explain. Each fact is { part, topic, text }, with part 0 for the whole SDP
// and a number for a stream's place in it; miss is for what's easy to miss, and on finds the line it comes from. "This
// side" is always who's meant, so the two sides' facts can be compared. It reads the text: what the two sides agreed is
// SIPSorcery's to say (lanes.js). No DOM here, so Node can test it.

import { DIRECTION, kindOf, parse } from "./sdptext.js";

const EXTENSIONS = [
  [/sdes:mid$/, "MID", "says which stream each packet belongs to"],
  [/transport-wide-cc/, "Transport-wide CC", "numbers every packet, so the bandwidth can be estimated"],
  [/ssrc-audio-level$/, "Audio level", "says how loud each packet is, without decoding it"],
  [/abs-send-time$/, "Send time", "says when each packet was sent, so the bandwidth can be estimated"],
  [/toffset$/, "Time offset", "says how long each packet waited before it was sent"],
  [/video-orientation$/, "Orientation", "says which way up the video is"],
  [/playout-delay$/, "Playout delay", "says how long to hold video before showing it"],
  [/sdes:rtp-stream-id$/, "RID", "says which simulcast version a packet belongs to"],
  [/repaired-rtp-stream-id$/, "Repaired RID", "says which simulcast version a resent packet belongs to"],
  [/abs-capture-time$/, "Capture time", "says when the sound or picture was captured"],
];
const H264_PROFILES = [[/^42e0/i, "Constrained Baseline"], [/^4200/i, "Baseline"], [/^4d/i, "Main"], [/^64/i, "High"]];
const WAYS = { sendrecv: "Sends and receives", sendonly: "Only sends", recvonly: "Only receives", inactive: "Nothing either way for now" };
const listed = (xs) => xs.length < 2 ? xs.join("") : `${xs.slice(0, -1).join(", ")} and ${xs[xs.length - 1]}`;
const many = (n, one, more) => `${n} ${n === 1 ? one : more ?? one + "s"}`;
const called = (p) => p.kind === "application" ? "data" : p.kind;

export const headline = (text, type) => {
  const streams = parse(text).slice(1), open = streams.filter((p) => p.open), shut = streams.filter((p) => !p.open && p.port === 0), broken = streams.filter((p) => Number.isNaN(p.port));
  const names = (xs) => listed(xs.map((p) => p.kind === "application" ? "a data channel" : p.kind || "something unnamed"));
  const also = (xs, one, more) => xs.length ? ` ${names(xs).replace(/^./, (x) => x.toUpperCase())} ${xs.length > 1 ? more : one}.` : "";
  return `${type === "offer" ? "An offer" : "An answer"} with ${open.length ? names(open) : "nothing open"}.${also(shut, "is closed", "are closed")}${also(broken, "has no port", "have no port")}`;
};

export const explain = (text) => {
  const [session, ...streams] = parse(text), facts = [], open = streams.filter((p) => p.open);
  const say = (part, topic, words, on, miss) => facts.push({ part, topic, text: words, on, miss: !!miss });
  const line = (p, start) => p.lines.find((x) => x.startsWith(start))?.slice(start.length);

  streams.forEach((p, i) => {
    const at = i + 1;
    if (!p.open) { say(at, "Direction", Number.isNaN(p.port) ? "No port, so it can’t be used" : "Closed", /^m=/); return; }
    if (p.kind === "application") {
      const size = Number(line(p, "a=max-message-size:")), port = line(p, "a=sctp-port:");
      say(at, "Messages", `${size ? `Up to ${size >= 1024 ? `${Math.round(size / 1024)} KB` : `${size} bytes`} each` : "No size limit given, which means 64 KB"}${port ? `, on SCTP port ${port}` : ""}`, /^a=(max-message-size|sctp-port)/);
      return;
    }
    say(at, "Direction", WAYS[p.dir], DIRECTION);
    if (!["audio", "video", "text"].includes(p.kind)) { say(at, "Protocol", `${p.proto} ${p.formats.join(" ")}`, /^m=/); return; }
    const maps = p.lines.map((x) => /^a=rtpmap:(\d+) ([^/]+)\/(\d+)/.exec(x)).filter(Boolean).filter((m) => p.formats.includes(m[1]));
    const named = (name) => maps.filter((m) => m[2].toLowerCase() === name);
    const settings = (m) => Object.fromEntries((line(p, `a=fmtp:${m[1]} `) ?? "").split(";").map((x) => x.trim().split("=")));
    const [best, ...rest] = p.codecs;
    say(at, "Codecs", !best ? "None" : `${best}${rest.length ? ` first, then ${rest.length > 3 ? `${rest.slice(0, 3).join(", ")} and ${rest.length - 3} more` : listed(rest)}` : ""}${named("telephone-event").length ? ". Key presses go as events" : ""}`, /^a=rtpmap/);
    const feedback = (what) => p.lines.some((x) => new RegExp(`^a=rtcp-fb:\\S+ ${what}$`).test(x));

    if (named("opus").length) {
      const opus = settings(named("opus")[0]), rate = Number(opus.maxplaybackrate ?? 48000);
      if (opus.useinbandfec === "1") say(at, "Lost sound", "Can be patched from the next packet (opus FEC)", /useinbandfec/);
      if (rate < 48000) say(at, "Opus quality", `Plays a ${rate / 1000} kHz sample rate at most, though the codec line says 48000`, /maxplaybackrate/, true);
      say(at, "Opus stereo", opus.stereo === "1" ? "Asks for stereo" : "Prefers mono. The /2 in opus/48000/2 is always there", /^a=rtpmap:\d+ opus/i, true);
    }
    const h264 = named("h264").map((m) => settings(m)["profile-level-id"]).filter(Boolean);
    if (h264.length) {
      const level = parseInt(h264[0].slice(4), 16) / 10, profile = H264_PROFILES.find(([x]) => x.test(h264[0]))?.[1] ?? h264[0];
      say(at, "H264 limit", `${profile}, level ${level}${level === 3.1 ? ": up to about 720p at 30 frames a second" : ""}${h264.length > 1 ? `, and ${many(h264.length - 1, "more version")}` : ""}`, /profile-level-id/, true);
    }
    if (p.kind === "video") {
      const asks = [feedback("nack") && "lost packets again", (feedback("nack pli") || feedback("ccm fir")) && "a new key frame"].filter(Boolean);
      say(at, "Lost video", asks.length ? `Can ask for ${listed(asks)}` : "Can’t ask for lost packets or a new key frame", asks.length ? /^a=rtcp-fb:\S+ (nack|ccm fir)/ : /^m=/);
      const rtx = named("rtx").length > 0;
      if (feedback("nack")) say(at, "Resent video", rtx ? "Goes in a stream of its own (rtx)" : "Goes in with the rest, as there’s no rtx", rtx ? /^a=rtpmap:\d+ rtx/i : /^m=/, !rtx);
    }
    const numbered = p.lines.some((x) => x.startsWith("a=extmap:") && /transport-wide-cc/.test(x));
    const reports = feedback("transport-cc"), name = kindOf(p).name;
    if (reports) say(at, `${name} bandwidth`, "Estimated from reports on every packet", /^a=rtcp-fb:\S+ transport-cc/);
    else if (numbered) say(at, `${name} bandwidth`, "Packets are numbered for it, but no a=rtcp-fb line asks for reports on them", /^a=extmap:.*transport-wide-cc/, true);
  });

  // An extension's the same thing on every stream that has it, so it's said once.
  const found = new Map();
  for (const p of open) for (const x of p.lines) {
    const uri = /^a=extmap:\S+ (\S+)/.exec(x)?.[1];
    if (uri) found.set(uri, [...(found.get(uri) ?? []), called(p)]);
  }
  const known = (uri) => (EXTENSIONS.findIndex(([x]) => x.test(uri)) + EXTENSIONS.length + 1) % (EXTENSIONS.length + 1);
  for (const [uri, on] of [...found].sort(([a], [b]) => known(a) - known(b))) {
    const [, name, does] = EXTENSIONS[known(uri)] ?? [null, uri.split(/[/:]/).pop(), "isn’t one this page knows"];
    facts.push({ part: 0, topic: name, text: `Extension on ${listed(on)}: ${does}`, on: { test: (x) => x.startsWith("a=extmap:") && x.includes(uri) }, miss: true, extension: true });
  }
  if (open.length && !found.size && open.some((p) => p.kind !== "application")) say(0, "Extensions", "None", /^m=/, true);

  if (open.length) {
    const first = open[0], bundle = line(session, "a=group:BUNDLE ")?.split(" ") ?? [];
    if (open.length > 1) say(0, "Shared", open.every((p) => bundle.includes(p.mid)) ? "Every stream uses the same connection" : bundle.length > 1 ? "Only some streams share a connection" : "Each stream has a connection of its own", bundle.length ? /^a=group:BUNDLE/ : /^m=/);
    const addresses = [...new Set(first.lines.filter((x) => x.startsWith("a=candidate:")).map((x) => x.split(" ")[4]))];
    const names = addresses.filter((x) => x.endsWith(".local")).length, v6 = addresses.filter((x) => x.includes(":")).length, v4 = addresses.length - names - v6;
    const kinds = [v4 && `${v4} IPv4`, v6 && `${v6} IPv6`, names && `${names} behind a .local name`].filter(Boolean);
    const ice = line(first, "a=ice-ufrag:") ?? line(session, "a=ice-ufrag:"), all = first.lines.includes("a=end-of-candidates") || ![...first.lines, ...session.lines].some((x) => /^a=ice-options:.*trickle/.test(x));
    if (ice) say(0, "Addresses", `${kinds.length > 1 ? `${addresses.length} to try: ${listed(kinds)}` : names ? `${names} to try, hidden behind a .local name` : kinds.length ? `${kinds[0]} to try` : "None"}. ${all ? "That’s all of them" : "More can follow"}`, addresses.length ? /^a=candidate/ : /^a=ice-ufrag/);
    else {
      const address = (line(first, "c=") ?? line(session, "c=") ?? "").trim().split(" ").pop();
      if (address === "0.0.0.0") say(0, "Addresses", "0.0.0.0, which is the old way to put a call on hold", /^c=/, true);
      else say(0, "Addresses", `${address || "None"}, port ${first.port}`, /^c=/);
    }
    if (ice) say(0, "Port", first.port === 9 ? `9 is a stand-in. The real ones ${addresses.length ? "are in the a=candidate lines" : "come later"}` : `${first.port}`, /^m=/, first.port === 9);
    const setup = line(first, "a=setup:") ?? line(session, "a=setup:");
    const keys = first.lines.some((x) => x.startsWith("a=crypto:")), plain = keys ? "SRTP if the other side takes the keys in the SDP, or else none" : "None";
    say(0, "Encryption", !/TLS/.test(first.proto) ? (/SAVP/.test(first.proto) ? "SRTP, with its keys in the SDP" : plain) : `DTLS. ${{ actpass: "Either side can start the handshake", active: "This side starts the handshake", passive: "The other side starts the handshake" }[setup] ?? "Doesn’t say who starts the handshake"}`, /TLS/.test(first.proto) ? /^a=(fingerprint|setup)/ : keys ? /^a=crypto/ : /^m=/, keys && !/SAVP/.test(first.proto));
  }
  return facts;
};

// What there is to say where a fact isn't there: the other side's, or this side's since the last step.
const UNSAID = { "Opus quality": "No limit given" };

// The facts in sections: first what's easy to miss, as the page shows most of the rest, then the streams and the
// connection.
export const sections = (streams, facts) => {
  const missed = facts.filter((f) => f.miss);
  const out = [{ title: "Easy to miss", key: "miss", rows: [...missed.filter((f) => f.part === 0), ...missed.filter((f) => f.part)] }];
  out.push(...streams.map((p, i) => ({ title: kindOf(p).name, key: kindOf(p).key, rows: facts.filter((f) => f.part === i + 1 && !f.miss) })));
  out.push({ title: "Connection", key: "session", rows: facts.filter((f) => f.part === 0 && !f.miss) });
  return out.filter((x) => x.rows.length);
};
// What the last step or edit took out of streams that are still open: the easiest thing of all to miss.
export const gone = (was, facts, streams) => explain(was).filter((f) => f.topic !== "Shared" && (!f.part || streams[f.part - 1]?.open) && !facts.some((x) => x.part === f.part && x.topic === f.topic))
  .map((f) => ({ ...f, text: UNSAID[f.topic] ?? "No longer in this SDP", on: /^m=/, miss: true }));
export const factKey = (f) => `${f.part}|${f.topic}|${f.text}`;

// Two sides' facts a row each: one text where they say the same, or one each.
export const sideBySide = (ours, theirs) => {
  const same = (a, b) => a.part === b.part && a.topic === b.topic, all = [...ours, ...theirs.filter((b) => !ours.some((a) => same(a, b)))];
  return all.map((f) => {
    const a = ours.find((x) => same(x, f)), b = theirs.find((x) => same(x, f)), alike = !!a && !!b && a.text === b.text;
    const words = (x) => x?.text ?? UNSAID[f.topic] ?? "Not in this SDP";
    return { part: f.part, topic: f.topic, miss: !!(a?.miss || b?.miss), alike, both: alike ? a.text : "", ours: words(a), theirs: words(b), changed: { ours: !!a?.changed, theirs: !!b?.changed } };
  });
};
