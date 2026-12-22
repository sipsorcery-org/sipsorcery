// One SDP's text, read for the inspector's lanes: its m-lines, each with its direction and codecs, and what's wrong
// with it by itself. What two SDPs come to is SIPSorcery's to say (lanes.js), not this. No DOM here, so Node can
// test it (test/SIPSorcery.Cli.UnitTest/SdpPage).

const KINDS = { audio: { key: "audio", name: "Audio" }, video: { key: "video", name: "Video" }, application: { key: "data", name: "Data" }, text: { key: "text", name: "Text" } };

// A stream's name, and its colour's class.
export const kindOf = (part) => KINDS[part?.kind] ?? { key: "other", name: part?.kind ? part.kind.replace(/^./, (x) => x.toUpperCase()) : "Unknown" };

// Which of the streams of its kind a stream is: "2nd", or nothing for an only one.
export function whichOf(streams, stream) {
  const same = streams.filter((x) => x.kind === stream?.kind), at = same.indexOf(stream);
  return same.length > 1 ? ["1st", "2nd", "3rd"][at] ?? `${at + 1}th` : "";
}

// Formats that go with a codec, rather than one.
const HELPERS = /^(rtx|red|ulpfec|flexfec-03|telephone-event|CN)$/i;

// Payload types that need no a=rtpmap line (RFC 3551).
const FIXED = { 0: "PCMU", 3: "GSM", 4: "G723", 8: "PCMA", 9: "G722", 13: "CN", 15: "G728", 18: "G729", 26: "JPEG", 31: "H261", 34: "H263" };

export const DIRECTION = /^a=(sendrecv|sendonly|recvonly|inactive)$/;

// An SDP as the page has it: no blank lines at its ends, and \n after each line.
export const tidy = (sdp) => String(sdp ?? "").trim().split(/\r?\n/).join("\n");

const read = new Map();

// The SDP's parts, the session's lines first and then each m-line's: { kind, mid, at (its first line, from 0), lines },
// and an m-line's { port, proto, formats, dir, codecs, open }. It isn't open with port 0, unless it's bundle-only: that
// one's port is another's (RFC 9143 section 6). With no direction of its own it has the session's, or sendrecv.
export function parse(sdp) {
  if (read.has(sdp)) return read.get(sdp);
  if (read.size > 200) read.clear();
  const parts = [{ kind: "session", mid: null, at: 0, lines: [] }];
  sdp.split("\n").forEach((text, i) => {
    if (text.startsWith("m=")) {
      const [kind, port, proto, ...formats] = text.slice(2).split(" ");
      parts.push({ kind, port: parseInt(port, 10), proto: proto ?? "", formats: formats.filter(Boolean), mid: null, dir: null, codecs: [], at: i, lines: [] });
    }
    const p = parts[parts.length - 1];
    p.lines.push(text);
    if (text.startsWith("a=mid:")) p.mid = text.slice(6).trim();
    if (DIRECTION.test(text)) p.dir = text.slice(2);
    const codec = /^a=rtpmap:(\d+) ([^/]+)/.exec(text);
    if (codec && p.codecs) (p.names ??= {})[codec[1]] = codec[2];
  });
  for (const p of parts.slice(1)) {
    p.dir ??= parts[0].dir ?? "sendrecv";
    p.open = p.port > 0 || (p.port === 0 && p.lines.includes("a=bundle-only"));
    // In the order of the m= line, which is the order of preference.
    p.codecs = [...new Set(p.formats.map((f) => p.names?.[f] ?? FIXED[f]).filter((x) => x && !HELPERS.test(x)))];
  }
  read.set(sdp, parts);
  return parts;
}

// The SDP's streams, which go by their place in it, as an offer and its answer do: an edit can lose or repeat a mid.
export const streamsOf = (text) => (text ? parse(text).slice(1) : []);

// What a stream's card says of its direction.
export const dirOf = (p) => (!p ? null : Number.isNaN(p.port) ? "no port" : !p.open ? "closed (port 0)" : p.kind === "application" ? "open" : p.dir);

// ---- Whether it's valid ----

const FLAGS = /^a=(sendrecv|sendonly|recvonly|inactive|rtcp-mux|rtcp-mux-only|rtcp-rsize|end-of-candidates|extmap-allow-mixed|ice-lite|ice-mismatch|bundle-only|msrp-cema)$/;

// What's wrong with an SDP by itself, against RFC 8866 and, for a DTLS stream, what RFC 8842 and RFC 8839 have it
// carry: { line (from 0), text, ignored }, the worst first. An ignored line is one a reader passes over (RFC 8866
// section 5.13), which is what happens to a mistyped a=sendrecv. line is null for something that isn't there at all.
export function validate(sdp) {
  const bad = [], add = (line, text, ignored) => bad.push({ line, text, ignored: !!ignored });
  const lines = sdp.replace(/\n+$/, "").split("\n"), parts = parse(sdp), session = parts[0];
  const has = (p, start) => p.lines.some((x) => x.startsWith(start));
  lines.forEach((x, i) => {
    if (!/^[a-z]=/.test(x)) add(i, x ? "a line is a letter, = and a value" : "it’s blank");
    else if (/^a=[^:]*$/.test(x) && !FLAGS.test(x)) add(i, `${x.slice(2) || "nothing"} isn’t an attribute this page knows, so it’s ignored`, true);
    else if (x.startsWith("a=rtpmap:") && !/^a=rtpmap:\d+ [^\s/]+\/\d+(\/\S+)?\s*$/.test(x)) add(i, "a=rtpmap has a payload type, then name/clock rate");
  });
  if (lines[0] !== "v=0") add(0, "an SDP starts with v=0");
  const o = session.lines.findIndex((x) => x.startsWith("o="));
  if (o < 0) add(null, "There’s no o= line");
  else if (session.lines[o].slice(2).trim().split(/\s+/).length !== 6) add(o, "an o= line has six fields");
  for (const start of ["s=", "t="]) if (!has(session, start)) add(null, `There’s no ${start} line`);
  if (parts.length === 1) add(null, "There’s no m= line, so there are no streams");
  const mids = parts.slice(1).map((p) => p.mid);
  for (const p of parts.slice(1)) {
    if (!/^m=[a-z]+ \d+(\/\d+)? \S+( \S+)+\s*$/.test(p.lines[0])) { add(p.at, "an m= line has a kind, a port, a protocol and its formats"); continue; }
    if (p.port > 65535) add(p.at, "the port is over 65535");
    const rtp = /RTP\//.test(p.proto), wrong = rtp && p.formats.find((f) => !/^\d+$/.test(f) || +f > 127);
    if (wrong) add(p.at, `${wrong} isn’t a payload type, which is a number up to 127`);
    if (p.mid !== null && mids.indexOf(p.mid) !== mids.lastIndexOf(p.mid) && parts[1 + mids.indexOf(p.mid)] !== p) add(p.at + p.lines.findIndex((x) => x.startsWith("a=mid:")), `another stream has mid ${p.mid}`);
    const directions = p.lines.map((x, i) => (DIRECTION.test(x) ? i : -1)).filter((i) => i >= 0);
    if (directions.length > 1) add(p.at + directions[1], "it’s a second direction for this stream");
    if (!p.open) continue;
    if (!has(p, "c=") && !has(session, "c=")) add(p.at, "the stream has no c= line");
    if (rtp && !wrong) {
      const missing = p.formats.find((f) => +f >= 96 && !p.lines.some((x) => x.startsWith(`a=rtpmap:${f} `)));
      if (missing) add(p.at, `payload type ${missing} has no a=rtpmap line`);
    }
    if (/TLS/.test(p.proto) && p.port) {
      const need = ["a=ice-ufrag:", "a=ice-pwd:", "a=fingerprint:", "a=setup:"].find((x) => !has(p, x) && !has(session, x));
      if (need) add(p.at, `the stream has no ${need.slice(0, -1)} line`);
    }
  }
  const bundle = session.lines.findIndex((x) => x.startsWith("a=group:BUNDLE"));
  if (bundle >= 0) {
    const lost = session.lines[bundle].trim().split(/\s+/).slice(1).find((x) => !mids.includes(x));
    if (lost !== undefined) add(bundle, `no stream has mid ${lost}`);
  }
  const place = (e) => e.line ?? lines.length;      // what isn’t there at all comes after what can be gone to
  return bad.sort((a, b) => a.ignored - b.ignored || place(a) - place(b));
}

export const sayError = (e) => (e.line === null ? e.text : `Line ${e.line + 1}: ${e.text}`);
