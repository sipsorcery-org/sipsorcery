// Tests for lab.js, which both of the lab's pages are wired with (lanespage.js and inspector.js): the order the lab's
// states come in. Run by SdpPageTests.cs with Node. The lab is played here, for an action's answer and a push to come
// when the test says so; nothing's drawn.

import { test } from "node:test";
import assert from "node:assert/strict";
import { connectLab, wireLab } from "./lab.js";

const stateOf = (version, signalingState, more = {}) => ({
  mode: "browser", started: "2026-12-22T09:00:00Z", busy: false, error: null, sides: { ours: { signalingState } },
  actions: [{ action: signalingState === "stable" ? "offer" : "rollback", side: "ours" }], version, ...more,
});

const settle = () => new Promise((resolve) => setImmediate(resolve));

// A page of a lab that's at version 1, stable, wired as both pages are.
async function openPage() {
  const answers = [], listeners = {}, page = { state: null, reloaded: 0 };
  let source = null;
  globalThis.location = { reload: () => page.reloaded++ };
  globalThis.EventSource = class {
    constructor() { source = this; this.on = {}; }
    addEventListener(name, handler) { this.on[name] = handler; }
  };
  globalThis.fetch = (url, options) => (options.method === "POST" ? new Promise((resolve) => answers.push(resolve))
    : Promise.resolve({ ok: true, headers: new Headers({ "Content-Type": "application/json" }), json: async () => stateOf(1, "stable") }));

  const show = (state) => { page.state = state; };
  const lab = await connectLab({ lines() {}, state: show, status() {} });
  wireLab({ addEventListener: (name, handler) => { listeners[name] = handler; } }, lab, () => page.state, show);

  return Object.assign(page, {
    click: () => { const button = { dataset: { act: "0" } }; listeners.click({ target: { closest: () => button } }); },
    push: (state) => source.on.lab({ data: JSON.stringify(state) }),
    // Answers the first action that hasn't been.
    answer: async (body) => { answers.shift()({ json: async () => body }); await settle(); },
    shown: () => [page.state.version, page.state.sides.ours.signalingState, page.state.actions[0].action, page.state.error],
  });
}

test("an action's answer is shown, and so is a push after it", async () => {
  const page = await openPage();
  page.click();
  await page.answer(stateOf(2, "have_local_offer"));
  assert.deepEqual(page.shown(), [2, "have_local_offer", "rollback", null]);
  page.push(stateOf(3, "stable"));
  assert.deepEqual(page.shown(), [3, "stable", "offer", null]);
});

test("an answer that comes after a newer push is out of date, and isn't shown", async () => {
  const page = await openPage();
  page.click();
  page.push(stateOf(3, "stable"));
  await page.answer(stateOf(2, "have_local_offer"));
  assert.deepEqual(page.shown(), [3, "stable", "offer", null]);
});

test("a push that comes after a newer answer isn't shown either, and the next one is", async () => {
  const page = await openPage();
  page.click();
  await page.answer(stateOf(3, "have_local_offer"));
  page.push(stateOf(2, "stable", { busy: true }));
  assert.deepEqual(page.shown(), [3, "have_local_offer", "rollback", null]);
  page.push(stateOf(4, "stable"));
  assert.deepEqual(page.shown(), [4, "stable", "offer", null]);
});

test("an answer's error is shown, however old its state is", async () => {
  const page = await openPage();
  page.click();
  page.push(stateOf(3, "stable"));
  await page.answer(stateOf(2, "have_local_offer", { error: "There's nothing waiting to be sent." }));
  assert.deepEqual(page.shown(), [3, "stable", "offer", "There's nothing waiting to be sent."]);

  // The error the newest state has stays, when an older answer has none.
  page.click();
  page.push(stateOf(5, "stable", { error: "The browser's page has gone." }));
  await page.answer(stateOf(4, "have_local_offer"));
  assert.deepEqual(page.shown(), [5, "stable", "offer", "The browser's page has gone."]);

  // One with no state at all, from an action the lab didn't take, goes with the state there is; and the next action's
  // answer clears it, with a state that's the same.
  page.click();
  page.push(stateOf(6, "stable"));
  await page.answer({ error: "The request has no action." });
  assert.deepEqual(page.shown(), [6, "stable", "offer", "The request has no action."]);
  page.click();
  await page.answer(stateOf(6, "stable"));
  assert.deepEqual(page.shown(), [6, "stable", "offer", null]);
});

test("another lab's push loads the page again, whatever its number", async () => {
  const page = await openPage();
  page.push(stateOf(7, "stable"));
  page.push(stateOf(1, "stable", { started: "2026-12-22T09:05:00Z" }));
  assert.equal(page.reloaded, 1);
  assert.equal(page.state.version, 7);
});
