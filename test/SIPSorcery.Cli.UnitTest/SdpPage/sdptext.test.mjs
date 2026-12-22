// Tests for sdptext.js, the inspector's reading of one SDP, and explain.js, which puts it in plain English. Run by
// SdpPageTests.cs with Node. corpus.json has the SDPs of the golden tests' corpus, by name: what real clients send.

import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { dirOf, parse, sayError, streamsOf, tidy, validate } from "./sdptext.js";
import { explain, factKey, gone, headline, sections, sideBySide } from "./explain.js";

const corpus = Object.fromEntries(Object.entries(JSON.parse(readFileSync(new URL("./corpus.json", import.meta.url), "utf8")))
  .filter(([, x]) => x.startsWith("v=0")).map(([name, x]) => [name, tidy(x)]));
const errors = (text) => validate(text).map((e) => `${e.ignored ? "(ignored) " : ""}${sayError(e)}`);
const change = (text, from, to) => { assert.ok(text.includes(from), `${from} isn't in the SDP`); return text.replace(from, to); };
const fact = (facts, topic, part) => facts.find((f) => f.topic === topic && (part === undefined || f.part === part))?.text;

// ---- One SDP ----

test("the SDPs real clients send are valid, and the ones made to be wrong aren't", () => {
  const wrong = { Issue1789BadPort: /an m= line has a kind, a port/, Issue1789UnknownKind: /payload type 96 has no a=rtpmap/, ChromeAnswerLeavesOutVideo: /no stream has mid 1/, ISSUE_1789_SESSION: /no m= line/ };
  assert.ok(Object.keys(corpus).length > 30);
  for (const [name, text] of Object.entries(corpus)) {
    if (wrong[name]) assert.match(errors(text).join("\n"), wrong[name], name);
    else assert.deepEqual(errors(text), [], name);
  }
});

test("what's wrong is said with its line", () => {
  const offer = corpus.ChromeOffer, says = (text, what) => assert.ok(errors(text).some((e) => what.test(e)), `${what} isn't in: ${errors(text).join("; ")}`);
  const audio = offer.split("\n").findIndex((x) => x.startsWith("m=audio")) + 1;
  says(offer.replace(/^m=audio \d+ /m, "m=audio "), new RegExp(`^Line ${audio}: an m= line has`));
  says(change(offer, "t=0 0", "t=0 0\nhello"), /a line is a letter, = and a value/);
  says(change(offer, "t=0 0", "t=0 0\n"), /it’s blank/);
  says(change(offer, "v=0\n", ""), /^Line 1: an SDP starts with v=0/);
  says(change(offer, "t=0 0\n", ""), /^There’s no t= line/);
  says(offer.replace(/^a=fingerprint.*\n/gm, ""), /no a=fingerprint line/);
  says(change(corpus.AsteriskOffer, "a=sendrecv", "a=sendrecv\na=recvonly"), /second direction/);
  says(change(corpus.AsteriskOffer, "c=IN IP4 192.0.2.20\n", ""), /no c= line/);
  says(change(corpus.AsteriskOffer, "RTP/AVP 0 8 101", "RTP/AVP 0 8 200"), /200 isn’t a payload type/);
  says(change(corpus.AsteriskOffer, "18324", "70000"), /over 65535/);
  says("", /starts with v=0/);
});

test("an attribute nobody knows is ignored, which isn't an error", () => {
  const [first, ...rest] = validate(change(corpus.AsteriskOffer, "a=sendrecv", "a=sendrcv"));
  assert.equal(rest.length, 0);
  assert.equal(first.ignored, true);
  assert.match(first.text, /sendrcv isn’t an attribute/);
});

test("a stream has the session's direction if it has none, and sendrecv if neither has", () => {
  const offer = change(corpus.AsteriskOffer, "\na=sendrecv", "");
  assert.equal(streamsOf(offer)[0].dir, "sendrecv");
  assert.equal(streamsOf(change(offer, "t=0 0", "t=0 0\na=sendonly"))[0].dir, "sendonly");
  assert.equal(streamsOf(change(corpus.AsteriskOffer, "t=0 0", "t=0 0\na=sendonly"))[0].dir, "sendrecv");
});

test("a stream with port 0 is closed, unless it's bundle-only", () => {
  const shut = corpus.AsteriskOffer.replace(/^m=audio \d+/m, "m=audio 0");
  assert.equal(dirOf(streamsOf(shut)[0]), "closed (port 0)");
  assert.equal(dirOf(streamsOf(change(shut, "a=sendrecv", "a=bundle-only\na=sendrecv"))[0]), "sendrecv");
});

test("a stream's codecs are in the m= line's order, without what isn't one", () => {
  assert.deepEqual(streamsOf(corpus.AsteriskOffer)[0].codecs, ["PCMU", "PCMA"]);
  assert.deepEqual(streamsOf(change(corpus.AsteriskOffer, "RTP/AVP 0 8 101", "RTP/AVP 8 0 101"))[0].codecs, ["PCMA", "PCMU"]);
  assert.ok(!streamsOf(corpus.ChromeOffer).some((p) => p.codecs.includes("rtx")));
});

test("line ends of either sort are read alike", () => {
  assert.equal(tidy("v=0\r\ns=-\r\n"), "v=0\ns=-");
  assert.equal(parse(tidy(corpus.ChromeOffer.split("\n").join("\r\n"))), parse(corpus.ChromeOffer));
});

// ---- Explain ----

test("every SDP can be explained, and each fact finds its line", () => {
  for (const [name, text] of Object.entries(corpus)) {
    const facts = explain(text), lines = text.split("\n");
    assert.match(headline(text, "offer"), /^An offer with /, name);
    for (const f of facts) assert.ok(typeof f.text === "string" && !/undefined|NaN|null/.test(f.text), `${name}: ${f.topic}: ${f.text}`);
    for (const f of facts.filter((x) => x.extension)) assert.ok(lines.some((x) => f.on.test(x)), `${name}: ${f.topic}`);
  }
});

test("a SIP call's offer, held the new way and the old", () => {
  const facts = explain(corpus.AsteriskOffer);
  assert.equal(headline(corpus.AsteriskOffer, "offer"), "An offer with audio.");
  assert.equal(fact(facts, "Direction"), "Sends and receives");
  assert.equal(fact(facts, "Codecs"), "PCMU first, then PCMA. Key presses go as events");
  assert.equal(fact(facts, "Addresses"), "192.0.2.20, port 18324");
  assert.equal(fact(facts, "Encryption"), "None");
  assert.equal(fact(explain(corpus.AsteriskHoldOffer), "Direction"), "Only sends");
  const old = explain(change(corpus.AsteriskOffer, "c=IN IP4 192.0.2.20", "c=IN IP4 0.0.0.0")).find((f) => f.topic === "Addresses");
  assert.match(old.text, /old way to put a call on hold/);
  assert.equal(old.miss, true);
});

test("keys in the SDP are said to be needed, or taken if the other side can", () => {
  assert.equal(fact(explain(corpus.PjsipSavpOffer), "Encryption"), "SRTP, with its keys in the SDP");
  assert.match(fact(explain(corpus.PjsipOptionalSrtpOffer), "Encryption"), /if the other side takes the keys/);
  assert.match(fact(explain(corpus.ChromeOffer), "Encryption"), /^DTLS\. Either side can start/);
});

test("an extension on more than one stream is said once, and is easy to miss", () => {
  const facts = explain(corpus.ChromeOffer), mid = facts.filter((f) => f.topic === "MID");
  assert.equal(mid.length, 1);
  assert.match(mid[0].text, /^Extension on audio and video:/);
  const [missed] = sections(streamsOf(corpus.ChromeOffer), facts);
  assert.equal(missed.title, "Easy to miss");
  assert.ok(missed.rows.some((f) => f.topic === "MID"));
});

test("what an edit took out is said, and two sides' facts are put together", () => {
  const was = corpus.ChromeOffer, now = was.split("\n").filter((x) => !/^a=extmap:.*transport-wide-cc/.test(x)).join("\n"), facts = explain(now);
  assert.ok(gone(was, facts, streamsOf(now)).some((f) => f.topic === "Transport-wide CC" && f.text === "No longer in this SDP"));
  assert.deepEqual(gone(was, explain(was), streamsOf(was)), []);

  const rows = sideBySide(explain(corpus.AsteriskOffer), explain(corpus.AsteriskHoldOffer));
  assert.deepEqual([rows.find((f) => f.topic === "Direction").ours, rows.find((f) => f.topic === "Direction").theirs], ["Sends and receives", "Only sends"]);
  assert.equal(rows.find((f) => f.topic === "Codecs").alike, true);
  assert.equal(new Set(rows.map(factKey)).size, rows.length);
});
