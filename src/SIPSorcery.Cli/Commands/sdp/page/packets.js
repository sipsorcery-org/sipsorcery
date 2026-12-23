// What the packets did after an exchange, for its arrows and the box: the trace's last observed event before the next
// offer (sdp lab writes them, SdpPacketWatch.cs). What they come to, and the words for it, are the CLI's: this only puts
// them on the page. No DOM here, so Node can test it.
//
// A stream of the event is { kind, mid, remoteMLineIndex, in (what they send), out (what we send), checks: [{ severity:
// Bad|Odd|Info, note, text }], counters }. In and out are Waiting (agreed, none yet), Flowing, Quiet (agreed, none for a
// while), Idle (agreed, with nothing to send), Wrong (there are some that weren't agreed, or are no use), or left out.

import { kindOf, whichOf } from "./sdptext.js";

const SEEN = { Flowing: "solid", Wrong: "wrong", Waiting: "hollow", Quiet: "hollow", Idle: "hollow" };

// The stream at a place in the SDP, from a snapshot's streams or an observed event's.
export const streamAt = (streams, i, mid) => streams.find((x) => x.remoteMLineIndex === i) ?? streams.find((x) => x.remoteMLineIndex == null && x.mid != null && x.mid === mid);

// An arrow (lanes.js) with what its packets are doing: packets is { left, right }, each "solid", "hollow", "wrong" or
// null, with a note to go under the label, or null. One that's agreed to have no media only has a half for packets that
// come all the same.
export function withPackets(link, stream) {
  const left = SEEN[stream?.in] ?? null, right = SEEN[stream?.out] ?? null, wrong = left === "wrong" || right === "wrong";
  if ((!left && !right) || (!link.left && !link.right && !wrong)) return link;
  const isEarly = [stream.in, stream.out].every((x) => !x || x === "Waiting");
  const note = stream.checks.find((c) => c.note)?.note ?? (isEarly ? "no packets yet" : null);
  const way = left && right ? "both ways" : right ? "from us to them" : "from them to us";
  return { ...link, left: !!left, right: !!right, packets: { left, right }, note, wrong, says: [link.label, way, note].filter(Boolean).join(", ") };
}

// What the packets come to, for the box: { bad, odd, info (what to say, a line each), waiting, flowing }. parts is the
// SDP's streams, for their names.
export function sayPackets(streams, parts) {
  const all = streams.flatMap((x) => {
    const part = parts[x.remoteMLineIndex] ?? parts.find((p) => x.mid != null && p.mid === x.mid) ?? { kind: x.kind };
    const which = whichOf(parts, part), name = kindOf(part).name;
    return x.checks.map((c) => ({ severity: c.severity, text: `${which ? `${which} ${name.toLowerCase()}` : name}: ${c.text}` }));
  });
  const of = (severity) => all.filter((x) => x.severity === severity).map((x) => x.text);
  const states = streams.flatMap((x) => [x.in, x.out]);
  return { bad: of("Bad"), odd: of("Odd"), info: of("Info"), waiting: states.includes("Waiting"), flowing: states.includes("Flowing") };
}
