// An SDP's lines marked against the same side's previous SDP: unchanged, changed (with what it was), new, or gone.
// Shared: the softphone's Streams tab (streams.js) shows each offer and answer with it, and the SIPSorcery CLI's SDP
// inspector page (`sipsorcery sdp view`) embeds this file as it is. So it imports nothing, and touches no DOM: it
// returns HTML for a <pre>, each line a <span> with a class the page styles:
//   s    unchanged         c    new or changed, with <em>was …</em> or <em>new</em>
//   k    an m= line        del  gone since the previous SDP, with <em>removed</em>

const esc = (t) => String(t).replace(/[&<>"]/g, (ch) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[ch]));

// Lines are matched by what they set, so a=sendonly replaces a=sendrecv, a=rtpmap:96 another a=rtpmap:96, o= the o=
// line. A line that can come more than once with the same start (a candidate, an rtcp-fb, an ssrc) is its own key.
export function lineKey(line, section) {
  if (/^a=(sendrecv|sendonly|recvonly|inactive)$/.test(line)) return `${section}:dir`;
  const m = /^([a-z])=(.*)$/.exec(line);
  if (!m) return `${section}:${line}`;
  const [, type, value] = m;
  if (type !== "a") return `${section}:${type}`;
  const a = /^([^:]+)(?::(\S+))?/.exec(value);
  if (!a) return `${section}:${line}`;
  const [, name, first] = a;
  if (["candidate", "rtcp-fb", "ssrc", "ssrc-group", "extmap-allow-mixed", "msid"].includes(name)) return `${section}:${line}`;
  return `${section}:${name}${first !== undefined ? `:${first}` : ""}`;
}

// The SDP's lines, each with its key and section: 0 for the session's, then 1 on for each m= line's.
export function keyed(sdp) {
  const out = [];
  let section = 0;
  for (const raw of (sdp ?? "").split(/\r?\n/)) {
    const line = raw.trimEnd();
    if (!line) continue;
    if (line.startsWith("m=")) section++;
    out.push({ line, key: lineKey(line, section), section });
  }
  return out;
}

// The SDP as HTML, each line marked against prev (the same side's previous SDP); with no prev, just the lines.
export function sdpHtml(sdp, prev) {
  if (!sdp) return "";
  const cur = keyed(sdp);
  if (!prev) return cur.map((l) => `<span class="${l.line.startsWith("m=") ? "k" : ""}">${esc(l.line)}</span>`).join("");
  const before = new Map(keyed(prev).map((l) => [l.key, l]));
  const seen = new Set();
  const html = [];
  const removedIn = (section) => [...before.values()].filter((l) => l.section === section && !cur.some((c) => c.key === l.key));
  let section = 0;
  const flushRemoved = () => { for (const l of removedIn(section)) html.push(`<span class="del">${esc(l.line)}<em>removed</em></span>`); };
  for (const l of cur) {
    if (l.section !== section) { flushRemoved(); section = l.section; }
    seen.add(l.key);
    const was = before.get(l.key);
    const cls = l.line.startsWith("m=") ? " k" : "";
    if (was && was.line === l.line) html.push(`<span class="s${cls}">${esc(l.line)}</span>`);
    else if (was) html.push(`<span class="c${cls}">${esc(l.line)}<em>was ${esc(wasText(was.line, l.line))}</em></span>`);
    else html.push(`<span class="c${cls}">${esc(l.line)}<em>new</em></span>`);
  }
  flushRemoved();
  return html.join("");
}

// What a changed line was: just the words that differ when it's short ("2", "sendrecv"), else all of it.
export function wasText(was, now) {
  if (/^a=(sendrecv|sendonly|recvonly|inactive)$/.test(was)) return was.slice(2);
  const a = was.split(" "), b = now.split(" ");
  if (a.length === b.length) {
    const diff = a.filter((w, i) => w !== b[i]);
    if (diff.length && diff.length <= 2) return diff.join(" ");
  }
  return was;
}

// An SDP split at its m= lines: the session's lines, and each m= line's, as SDP text. sdpHtml takes either, and
// marks one m= line's against another's, as each is section 1 of its own.
export function sections(sdp) {
  const session = [], media = [];
  for (const raw of (sdp ?? "").split(/\r?\n/)) {
    const line = raw.trimEnd();
    if (!line) continue;
    if (line.startsWith("m=")) media.push([]);
    (media.length ? media[media.length - 1] : session).push(line);
  }
  return { session: session.join("\r\n"), media: media.map((m) => m.join("\r\n")) };
}
