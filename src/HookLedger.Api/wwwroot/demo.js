// HookLedger demo page. Talks only to this app's /demo endpoints; the server builds and signs
// every event, so nothing secret is ever in the browser.
"use strict";

(() => {
  const POLL_MS = 2000;
  const GIVE_UP_MS = 4 * 60 * 1000;
  const WAKE_HINT_MS = 6000;
  const LATE_CHARGE_AFTER_MS = 90 * 1000;

  const $ = (id) => document.getElementById(id);
  const scene = $("scene");
  const slips = $("slips");
  const log = $("log");
  const amount = $("amount");
  const paidState = $("paid-state");
  const wakingNote = $("waking");
  const again = $("again");
  const buttons = [...document.querySelectorAll("[data-scenario]")];
  const calm = matchMedia("(prefers-reduced-motion: reduce)");
  const narrow = matchMedia("(max-width: 1180px)");

  const timeFmt = new Intl.DateTimeFormat(undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" });
  const money = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });

  let run = null;
  let clockSkew = 0;

  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const beat = (ms) => sleep(calm.matches ? Math.min(ms, 150) : ms);

  async function call(method, path, body) {
    const response = await fetch(path, {
      method,
      headers: body ? { "Content-Type": "application/json" } : undefined,
      body: body ? JSON.stringify(body) : undefined,
    });
    // The log mixes our own times with the server's, so everything is shown on the server's clock.
    const serverDate = Date.parse(response.headers.get("Date") || "");
    if (serverDate) clockSkew = serverDate - Date.now();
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

  function say(text) { $("status").textContent = text; }

  function setStop(name, detail) {
    document.querySelector(`[data-stop="${name}"] span`).textContent = detail;
  }

  function makeSlip(kind, at) {
    const slip = $("slip").content.firstElementChild.cloneNode(true);
    slip.classList.add(kind);
    slip.dataset.at = at;
    slip.querySelector("strong").textContent = kind === "refund" ? "Refund" : "Charge";
    slip.querySelector(".price").textContent = kind === "refund" ? "-$42.00" : "$42.00";
    slips.append(slip);
    return slip;
  }

  const mark = (slip, text) => { slip.querySelector(".mark").textContent = text; };

  async function move(slip, at) {
    slip.classList.remove("sway");
    void slip.offsetWidth; // Settle the start position, so the move is animated from it.
    slip.dataset.at = at;
    await beat(860);
    if (at !== "dropped") slip.classList.add("sway");
  }

  function write(text, at, aside) {
    // Whole-second clocks can disagree by a tick; the log never runs backwards.
    run.lastLogAt = Math.max(at ? new Date(at).getTime() : Date.now() + clockSkew, run.lastLogAt);
    const time = document.createElement("time");
    time.textContent = timeFmt.format(run.lastLogAt);
    const line = document.createElement("span");
    line.textContent = text;
    if (aside) line.className = "aside";
    const row = document.createElement("li");
    row.className = "fresh";
    row.append(time, line);
    log.classList.add("used");
    log.append(row);
  }

  function showPayment(status, total, kept) {
    amount.className = "";
    if (kept === total) {
      amount.textContent = money.format(total / 100);
    } else {
      amount.replaceChildren(money.format(kept / 100), " ", Object.assign(document.createElement("s"), { textContent: money.format(total / 100) }));
    }
    paidState.hidden = false;
    paidState.dataset.kind = status;
    paidState.textContent = status;
  }

  function clearLine() {
    slips.replaceChildren();
    log.replaceChildren();
    log.classList.remove("used");
    amount.textContent = "Nothing recorded yet";
    amount.className = "empty";
    paidState.hidden = true;
    wakingNote.hidden = true;
    again.hidden = true;
    $("run-ref").textContent = "";
    scene.dataset.gate = "";
    document.querySelector('[data-stop="aside"]').classList.remove("on");
    setStop("checked", "Ready");
    setStop("queued", "Empty");
    setStop("aside", "");
    if (scene.dataset.worker !== "awake") setStop("worker", "Sleeps when idle");
    else setStop("worker", "Ready");
  }

  // ---- Moves happen one after another, however quickly the server gets through its work ----

  const onLine = (step) => {
    run.line = run.line.then(step);
    return run.line;
  };

  // Brings a slip to the signature check while the request is on its way, then sends it on.
  async function deliver(slip, request) {
    scene.dataset.gate = "";
    const arriving = move(slip, "gate").then(() => { scene.dataset.gate = "checking"; });
    setStop("checked", "Checking");
    let result;
    try {
      result = await request;
    } finally {
      await arriving;
    }
    await beat(650);
    return result;
  }

  async function accept(slip, text) {
    scene.dataset.gate = "ok";
    setStop("checked", "Genuine");
    mark(slip, "Signed");
    write(text);
    await beat(450);
    await move(slip, "queue");
  }

  const slipFor = (event) => event.type === "charge.refunded" ? run.refund : run.charge;
  const nameOf = (event) => event.type === "charge.refunded" ? "Refund" : "Charge";

  async function intoWorker(slip) {
    if (scene.dataset.worker !== "awake") {
      scene.dataset.worker = "awake";
      setStop("worker", "Awake");
      await beat(700);
    }
    setStop("queued", "Picked up");
    await move(slip, "worker");
    await beat(500);
  }

  async function playParked(event) {
    const slip = slipFor(event);
    await intoWorker(slip);
    write("Set aside: no charge on file for it yet.", null, true);
    document.querySelector('[data-stop="aside"]').classList.add("on");
    setStop("aside", "Waiting for its charge");
    setStop("worker", "Set the refund aside");
    mark(slip, "On hold");
    await move(slip, "aside");
  }

  async function playSettled(event, view) {
    const slip = slipFor(event);
    const isRefund = slip === run.refund;
    await intoWorker(slip);
    if (isRefund) document.querySelector('[data-stop="aside"]').classList.remove("on");

    if (event.status !== "Applied") {
      write(event.status === "Failed" ? `Failed: ${event.note || "see the logs"}` : `Left alone: ${event.note || "nothing to change"}`, event.processedAt, true);
      slip.remove();
      return;
    }

    run.applied += 1;
    mark(slip, "Applied");
    setStop("worker", run.applied === 1 ? "Applied 1 event" : `Applied ${run.applied} events`);
    await beat(350);
    await move(slip, "ledger");
    slip.remove();

    if (isRefund) write(event.attempts > 1 ? "Refund applied, now the charge is in." : "Refund applied to the payment.", event.processedAt);
    else write("Charge applied to the payment.", event.processedAt);

    const payment = view.payment;
    if (!payment) return;
    // The refund's own slip hasn't reached the ledger yet, so the payment still reads as paid.
    if (!isRefund && run.refund) showPayment("Paid", payment.amountMinor, payment.amountMinor);
    else showPayment(payment.status, payment.amountMinor, payment.amountMinor - payment.refundedMinor);
  }

  const isWaiting = (event) => event.status === "Pending" || event.status === "Parked";

  function follow(view) {
    const news = view.events.filter((e) => e.status !== "Pending" && run.seen.get(e.eventId) !== e.status);
    // The worker applies the charge before the refund that was waiting for it.
    news.sort((a, b) => (nameOf(a) === "Refund") - (nameOf(b) === "Refund"));
    for (const event of news) {
      run.seen.set(event.eventId, event.status);
      onLine(() => event.status === "Parked" ? playParked(event) : playSettled(event, view));
    }
    run.pending = view.events.filter((e) => e.status === "Pending").length;
    if (!run.pending) {
      wakingNote.hidden = true;
      if (scene.dataset.worker === "waking") scene.dataset.worker = "";
    }
  }

  // Runs every second while a message waits, so a sleeping worker never looks like a stuck page.
  function showWait() {
    if (!run || !run.pending) return;
    const waited = Date.now() - run.lastSendAt;
    if (waited < 2500) return;
    setStop("queued", run.pending === 1 ? "1 message waiting" : `${run.pending} messages waiting`);
    if (waited < WAKE_HINT_MS || run.applied || run.seen.size) return;
    scene.dataset.worker = "waking";
    setStop("worker", `Waking up, ${Math.round(waited / 1000)} s so far`);
    wakingNote.hidden = false;
  }
  setInterval(showWait, 1000);

  async function poll(isFinished) {
    while (Date.now() - run.startedAt < GIVE_UP_MS) {
      let view = null;
      try {
        view = await call("GET", `demo/payments/${run.ref}`);
      } catch (error) {
        if (error.status === 429) { say(error.message); await sleep(10000); continue; }
        if (error.status !== 404) say("Lost touch with the server for a moment. Trying again.");
      }
      if (view) {
        follow(view);
        if (isFinished(view)) {
          await run.line;
          return view;
        }
      }
      await sleep(POLL_MS);
    }
    return null;
  }

  const allSettled = (view) => !view.events.some(isWaiting);
  const TOO_LONG = "This is taking longer than it should. The worker may be busy, so try again in a minute.";

  async function send(path, body) {
    const result = await call("POST", path, body);
    run.lastSendAt = Date.now();
    run.pending = Math.max(run.pending, 1);
    return result;
  }

  // ---- The three runs ----

  async function start(scenario, slip) {
    const sent = await deliver(slip, send("demo/payments", { scenario }));
    run.ref = sent.paymentRef;
    $("run-ref").textContent = run.ref;
  }

  async function sendCharge() {
    run.charge = makeSlip("charge", "out");
    await start("charge", run.charge);
    say("The signature is genuine. HookLedger stores the charge, queues it and answers Stripe at once.");
    await accept(run.charge, "Charge arrived, checked and queued.");
  }

  async function runCharge() {
    await sendCharge();
    const view = await poll(allSettled);
    say(view ? "Done. One charge, recorded once, and the payment is marked paid." : TOO_LONG);
  }

  async function runDuplicate() {
    await sendCharge();
    say("Stripe isn't sure the first one landed, so it sends the same event again.");
    const copy = makeSlip("charge", "out");
    const second = await deliver(copy, send(`demo/payments/${run.ref}/resend`));
    if (second.result === "duplicate") {
      scene.dataset.gate = "copy";
      setStop("checked", "Copy turned away");
      mark(copy, "Copy");
      write("Same charge again. A copy, not stored.", null, true);
      say("HookLedger has seen this event before. It tells Stripe all is well and drops the copy.");
      await beat(500);
      await move(copy, "dropped");
    } else {
      write(`The second delivery was answered: ${second.result}.`);
    }
    const view = await poll(allSettled);
    say(view ? "Done. Two deliveries, one event in the ledger, and the customer's payment counted once." : TOO_LONG);
  }

  async function runRefundFirst() {
    run.refund = makeSlip("refund", "out");
    await start("refund-first", run.refund);
    say("The refund got here first. Watch what the worker does with a refund for a payment it has never seen.");
    await accept(run.refund, "Refund arrived, checked and queued.");
    const startedWaiting = Date.now();
    await poll((view) => view.events.some((e) => e.status !== "Pending") || Date.now() - startedWaiting > LATE_CHARGE_AFTER_MS);

    say("Now the charge turns up, late.");
    await beat(900);
    run.charge = makeSlip("charge", "out");
    await deliver(run.charge, send(`demo/payments/${run.ref}/charge`));
    await accept(run.charge, "Charge arrived late, checked and queued.");
    const view = await poll((v) => allSettled(v) && v.payment && v.payment.status === "Refunded");
    say(view ? "Done. The charge went in first, then the refund that was waiting. The payment ends up refunded, as it should." : TOO_LONG);
  }

  const runs = { charge: runCharge, duplicate: runDuplicate, "refund-first": runRefundFirst };

  async function startRun(scenario) {
    run = {
      ref: "", charge: null, refund: null, line: Promise.resolve(), seen: new Map(),
      startedAt: Date.now(), lastSendAt: Date.now(), pending: 0, applied: 0, lastLogAt: 0,
    };
    clearLine();
    for (const button of buttons) {
      button.disabled = true;
      button.setAttribute("aria-pressed", String(button.dataset.scenario === scenario));
    }
    say("Sending the sample event.");
    if (narrow.matches) $("stage").scrollIntoView({ behavior: calm.matches ? "auto" : "smooth", block: "start" });

    try {
      await runs[scenario]();
    } catch (error) {
      say(error.status === 429 || error.status === 503 ? error.message : `Something went wrong: ${error.message}`);
      scene.dataset.gate = "";
      setStop("checked", "");
    } finally {
      run.pending = 0;
      wakingNote.hidden = true;
      if (scene.dataset.worker === "waking") {
        scene.dataset.worker = "";
        setStop("worker", "Sleeps when idle");
      }
      for (const button of buttons) {
        button.disabled = false;
        button.removeAttribute("aria-pressed");
      }
      again.hidden = false;
    }
  }

  for (const button of buttons) button.addEventListener("click", () => startRun(button.dataset.scenario));

  again.addEventListener("click", () => {
    $("runs").scrollIntoView({ behavior: calm.matches ? "auto" : "smooth", block: "center" });
    buttons[0].focus({ preventScroll: true });
  });

  // Before the first run: one slip hangs at the start of the line.
  clearLine();
  makeSlip("charge", "wait");
})();
