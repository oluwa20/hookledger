// HookLedger demo page. Talks only to this app's /demo endpoints; the server builds and signs every
// event, so nothing secret is ever in the browser. "With HookLedger" shows what the server answers.
// "Without HookLedger" is worked out here: what a system that trusts each message as it comes would keep.
"use strict";

(() => {
  const POLL_MS = 2000;
  const GIVE_UP_MS = 4 * 60 * 1000;
  const WAKE_HINT_MS = 4000;
  const LATE_CHARGE_AFTER_MS = 90 * 1000;
  const PRICE = 4200;

  const $ = (id) => document.getElementById(id);
  const buttons = [...document.querySelectorAll("[data-run]")];
  const calm = matchMedia("(prefers-reduced-motion: reduce)");
  const money = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", minimumFractionDigits: 0 });
  const cash = (minor) => money.format(minor / 100);
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

  let run = null;

  async function call(method, path, body) {
    const response = await fetch(path, {
      method,
      headers: body ? { "Content-Type": "application/json" } : undefined,
      body: body ? JSON.stringify(body) : undefined,
    });
    let data = null;
    try { data = await response.json(); } catch { /* empty body */ }
    if (!response.ok) {
      const error = new Error((data && (data.detail || data.title)) || `The server answered ${response.status}.`);
      error.status = response.status;
      throw error;
    }
    return data;
  }

  // ---- What is on screen ----

  const say = (text) => { $("status").textContent = text; };

  function add(list, ...parts) {
    const row = document.createElement("li");
    row.className = "new";
    row.append(...parts);
    $(list).append(row);
    return row;
  }

  const make = (tag, text) => Object.assign(document.createElement(tag), { textContent: text });

  function line(side, isRefund, note, isOut) {
    const row = add(`${side}-lines`, make("span", isRefund ? "Refund to Sam" : "Sam paid"), make("b", cash(isRefund ? -PRICE : PRICE)));
    row.append(make("em", note || ""));
    row.classList.toggle("out", Boolean(isOut));
    return row;
  }

  const note = (row, text) => { row.querySelector("em").textContent = text; };

  const message = (isRefund) => add("messages", isRefund ? `Sam was refunded ${cash(PRICE)}` : `Sam paid ${cash(PRICE)}`);

  function total(side, minor, verdict) {
    const box = $(`${side}-total`);
    box.className = minor === null ? "idle" : "";
    box.textContent = minor === null ? "Not yet" : cash(minor);
    $(`${side}-verdict`).textContent = verdict || "";
  }

  // ---- Following the server ----

  // Runs every second while the server works, so a sleeping worker never looks like a stuck page.
  function showWait() {
    if (!run || !run.pending) return;
    const waited = Date.now() - run.lastSendAt;
    if (waited < WAKE_HINT_MS) return;
    if (!run.hinted) {
      run.hinted = true;
      say("The message is safe. HookLedger is waking up to record it, because it sleeps when nobody is using it. That can take up to a minute.");
    }
    $("waiting").hidden = false;
    $("waiting").textContent = `${Math.round(waited / 1000)} seconds so far`;
  }
  setInterval(showWait, 1000);

  async function poll(isFinished) {
    run.pending = true;
    while (Date.now() - run.startedAt < GIVE_UP_MS) {
      let view = null;
      try {
        view = await call("GET", `demo/payments/${run.ref}`);
      } catch (error) {
        if (error.status === 429) { say(error.message); await sleep(10000); continue; }
        if (error.status !== 404) say("Lost touch with the server for a moment. Trying again.");
      }
      if (view && isFinished(view)) {
        run.pending = false;
        $("waiting").hidden = true;
        return view;
      }
      await sleep(POLL_MS);
    }
    throw new Error("this is taking longer than it should. Please try again in a minute.");
  }

  const isWaiting = (event) => event.status === "Pending" || event.status === "Parked";
  const settled = (view) => view.payment && !view.events.some(isWaiting);
  const parked = (view) => view.events.some((event) => event.status === "Parked");
  const left = (view) => view.payment.amountMinor - view.payment.refundedMinor;

  async function send(path, body) {
    const result = await call("POST", path, body);
    run.lastSendAt = Date.now();
    return result;
  }

  // The verdict compares the server's own figure with what Sam should end up paying.
  function finish(view, expected, text) {
    const kept = left(view);
    total("hook", kept, kept === expected ? "Right." : `Not what we expected: ${cash(expected)}.`);
    say(text);
  }

  // ---- The three runs ----

  async function firstPayment() {
    message(false);
    say("The shop gets a message: Sam paid $42.");
    run.ref = (await send("demo/payments", { scenario: "charge" })).paymentRef;
    line("plain", false);
    total("plain", PRICE);
    return line("hook", false, "Genuine");
  }

  async function runDuplicate() {
    await firstPayment();
    await sleep(1600);
    message(false);
    say("The same message comes again.");
    const again = await send(`demo/payments/${run.ref}/resend`);
    line("plain", false);
    total("plain", 2 * PRICE, `Wrong. ${cash(PRICE)} too much.`);
    if (again.result === "duplicate") line("hook", false, "Repeat, not counted", true);
    else line("hook", false, `Answered: ${again.result}`);
    await sleep(900);
    finish(await poll(settled), PRICE, "Done. Two messages came in, and HookLedger recorded Sam's $42 once.");
  }

  async function runCharge() {
    await firstPayment();
    $("plain-verdict").textContent = "Right.";
    finish(await poll(settled), PRICE, "Done. One message came in, and the payment is recorded once.");
  }

  async function runRefundFirst() {
    message(true);
    say("The shop gets a refund message, but it has no payment from Sam yet.");
    run.ref = (await send("demo/payments", { scenario: "refund-first" })).paymentRef;
    const refund = line("hook", true, "Genuine");
    line("plain", true, "No payment found, dropped", true);
    total("plain", 0);
    const since = Date.now();
    await poll((view) => parked(view) || settled(view) || Date.now() - since > LATE_CHARGE_AFTER_MS);
    note(refund, "Kept aside for its payment");
    say("HookLedger keeps the refund aside, because its payment hasn't arrived.");
    await sleep(2400);

    message(false);
    say("Now the payment message turns up, late.");
    await send(`demo/payments/${run.ref}/charge`);
    line("plain", false);
    total("plain", PRICE, "Wrong. Sam got this money back.");
    line("hook", false, "Genuine");
    const view = await poll((v) => settled(v) && v.payment.status === "Refunded");
    note(refund, "Was kept aside, now recorded");
    finish(view, 0, "Done. The payment went in first, then the refund. Sam's $42 is recorded as paid back.");
  }

  const runs = {
    duplicate: { go: runDuplicate, story: "Sam buys shoes for $42. The shop gets the message twice." },
    "refund-first": { go: runRefundFirst, story: "Sam returns the shoes. The refund message arrives before the payment message." },
    charge: { go: runCharge, story: "Sam buys shoes for $42. The shop gets one message." },
  };

  async function start(name) {
    run = { ref: "", startedAt: Date.now(), lastSendAt: Date.now(), pending: false, hinted: false };
    $("story").textContent = runs[name].story;
    for (const list of ["messages", "plain-lines", "hook-lines"]) $(list).replaceChildren();
    total("plain", null);
    total("hook", null);
    $("waiting").hidden = true;
    for (const button of buttons) button.disabled = true;

    const stage = $("stage");
    const box = stage.getBoundingClientRect();
    if (box.top < 0 || box.bottom > innerHeight) stage.scrollIntoView({ behavior: calm.matches ? "auto" : "smooth", block: "start" });

    try {
      await runs[name].go();
    } catch (error) {
      say(error.status === 429 || error.status === 503 ? error.message : `Something went wrong: ${error.message}`);
    } finally {
      run.pending = false;
      $("waiting").hidden = true;
      for (const button of buttons) button.disabled = false;
    }
  }

  for (const button of buttons) button.addEventListener("click", () => start(button.dataset.run));
})();
