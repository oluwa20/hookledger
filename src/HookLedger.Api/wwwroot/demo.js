// HookLedger demo page. Talks only to this app's /demo endpoints; the server builds and signs
// every event, so nothing secret is ever in the browser.
"use strict";

(() => {
  const POLL_MS = 2000;
  const GIVE_UP_MS = 4 * 60 * 1000;
  const WAKE_HINT_MS = 6000;
  const LATE_CHARGE_AFTER_MS = 90 * 1000;

  const $ = (id) => document.getElementById(id);
  const runSection = $("run");
  const entriesBody = $("entries");
  const statusLine = $("status");
  const wakingNote = $("waking");
  const stamp = $("stamp");
  const amount = $("amount");
  const again = $("again");
  const choices = [...document.querySelectorAll(".choice")];

  let run = null;

  const timeFmt = new Intl.DateTimeFormat(undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
  const money = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });

  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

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

  function setStop(name, state, detail) {
    const stop = document.querySelector(`.stop[data-stop="${name}"]`);
    if (state) stop.dataset.state = state; else delete stop.dataset.state;
    stop.querySelector("[data-detail]").textContent = detail || "";
  }

  function say(text) { statusLine.textContent = text; }

  function setChoicesDisabled(disabled, scenario) {
    for (const choice of choices) {
      choice.disabled = disabled;
      choice.setAttribute("aria-pressed", String(disabled && choice.dataset.scenario === scenario));
    }
  }

  function addDelivery(label, sub, did, kind) {
    run.deliveries.push({ at: new Date(), label, sub, did, kind });
  }

  const typeLabel = (type) => type === "charge.refunded" ? "Refund" : type === "charge.succeeded" ? "Charge" : type;

  function eventOutcome(event) {
    switch (event.status) {
      case "Pending": return { text: "Waiting in the queue for the worker", kind: "" };
      case "Parked": return { text: "Set aside: there's no charge on file for this refund yet", kind: "aside" };
      case "Applied":
        return event.attempts > 1 && event.type === "charge.refunded"
          ? { text: "Applied once its charge arrived", kind: "" }
          : { text: "Applied to the payment", kind: "" };
      case "Ignored": return { text: `Left alone: ${event.note || "nothing to change"}`, kind: "" };
      case "Failed": return { text: `Failed: ${event.note || "see the logs"}`, kind: "aside" };
      default: return { text: event.status, kind: "" };
    }
  }

  function render(view) {
    // A set-aside is a moment in the story, so it stays on the sheet after the refund is applied.
    if (view) {
      for (const e of view.events) {
        if (e.status === "Parked" && !run.parkedNoted.has(e.eventId)) {
          run.parkedNoted.add(e.eventId);
          run.deliveries.push({
            at: new Date(),
            label: `${typeLabel(e.type)} event checked by the worker`,
            sub: e.eventId,
            did: "Set aside: there's no charge on file for this refund yet",
            kind: "aside",
          });
        }
      }
    }
    const rows = [];
    for (const d of run.deliveries) {
      rows.push({ at: d.at, what: d.label, sub: d.sub, did: d.did, kind: d.kind, key: `d-${d.label}-${d.at.getTime()}` });
    }
    if (view) {
      for (const e of view.events) {
        const outcome = eventOutcome(e);
        const processed = e.processedAt ? ` at ${timeFmt.format(new Date(e.processedAt))}` : "";
        rows.push({
          at: new Date(e.processedAt || e.receivedAt),
          what: `${typeLabel(e.type)} event processed`,
          sub: e.eventId,
          did: outcome.text + (e.status === "Applied" ? processed : ""),
          kind: outcome.kind,
          key: `e-${e.eventId}-${e.status}`,
          skip: e.status === "Pending" || e.status === "Parked",
        });
      }
    }
    const visible = rows.filter((r) => !r.skip).sort((a, b) => a.at - b.at);

    const fresh = new Set(visible.map((r) => r.key).filter((k) => !run.seen.has(k)));
    entriesBody.replaceChildren(...visible.map((r) => {
      const tr = document.createElement("tr");
      if (fresh.has(r.key)) tr.className = "fresh";
      const time = document.createElement("td");
      time.textContent = timeFmt.format(r.at);
      const what = document.createElement("td");
      const strong = document.createElement("span");
      strong.className = "what";
      strong.textContent = r.what;
      what.append(strong);
      if (r.sub) {
        const sub = document.createElement("span");
        sub.className = "sub";
        sub.textContent = r.sub;
        what.append(sub);
      }
      const did = document.createElement("td");
      did.textContent = r.did;
      if (r.kind) did.className = `did-${r.kind}`;
      tr.append(time, what, did);
      return tr;
    }));
    for (const k of fresh) run.seen.add(k);

    const payment = view && view.payment;
    if (payment) {
      amount.classList.remove("empty");
      const total = money.format(payment.amountMinor / 100);
      if (payment.status === "Refunded") {
        amount.replaceChildren(Object.assign(document.createElement("s"), { textContent: total }), ` ${money.format(0)}`);
      } else {
        amount.textContent = total;
      }
      showStamp(payment.status === "Refunded" ? "refunded" : payment.status === "Paid" ? "paid" : "other", payment.status.toUpperCase());
    } else {
      amount.textContent = "Nothing on file yet";
      amount.classList.add("empty");
      showStamp("waiting", "NOT YET");
    }
  }

  function showStamp(kind, text) {
    if (stamp.dataset.kind === kind && !stamp.hidden) return;
    stamp.hidden = false;
    stamp.dataset.kind = kind;
    stamp.textContent = text;
    // Restart the stamp animation.
    stamp.style.animation = "none";
    void stamp.offsetWidth;
    stamp.style.animation = "";
  }

  function updateTrack(view) {
    const events = view ? view.events : [];
    const pending = events.filter((e) => e.status === "Pending");
    const parked = events.filter((e) => e.status === "Parked");
    const done = events.filter((e) => e.status !== "Pending" && e.status !== "Parked");

    setStop("checked", "done", run.dupSeen ? "Genuine, and the copy was spotted" : "Genuine: the signature matches");

    if (pending.length) setStop("queued", "active", pending.length === 1 ? "1 message waiting" : `${pending.length} messages waiting`);
    else setStop("queued", "done", "Picked up");

    if (pending.length) {
      const waited = Date.now() - run.lastSendAt;
      setStop("worker", "active", waited > WAKE_HINT_MS ? `Waking up, ${Math.round(waited / 1000)} s so far` : "Starting");
    } else if (parked.length) {
      setStop("worker", "aside", "Set the refund aside for now");
    } else {
      setStop("worker", "done", `Processed ${done.length} event${done.length === 1 ? "" : "s"}`);
    }

    const payment = view && view.payment;
    if (payment) setStop("ledger", "done", `${payment.status}, ${money.format((payment.amountMinor - payment.refundedMinor) / 100)} kept`);
    else setStop("ledger", parked.length ? "aside" : null, parked.length ? "No payment yet" : "");

    const waitedLong = pending.length && Date.now() - run.lastSendAt > WAKE_HINT_MS;
    wakingNote.hidden = !waitedLong;
    if (waitedLong) {
      wakingNote.textContent =
        "The worker sleeps when nobody is using it, so this demo costs almost nothing to keep online. " +
        "Azure looks at the queue every 30 seconds and starts the worker when there's a message, " +
        "so the first event can take up to a minute. After that it's quick.";
    }
  }

  async function poll(isFinished) {
    while (Date.now() - run.startedAt < GIVE_UP_MS) {
      let view = null;
      try {
        view = await call("GET", `/demo/payments/${run.ref}`);
      } catch (error) {
        if (error.status === 429) { say(error.message); await sleep(10000); continue; }
        if (error.status !== 404) { say("Lost touch with the server for a moment. Trying again."); }
      }
      if (run.cancelled) return null;
      render(view);
      updateTrack(view);
      if (view && isFinished(view)) return view;
      await sleep(POLL_MS);
    }
    say("This is taking longer than it should. The worker may be busy; try again in a minute.");
    return null;
  }

  const allSettled = (view) => view.events.every((e) => e.status !== "Pending" && e.status !== "Parked");

  async function send(method, path, body) {
    const result = await call(method, path, body);
    run.lastSendAt = Date.now();
    return result;
  }

  async function chargeRun() {
    const first = await send("POST", "/demo/payments", { scenario: "charge" });
    run.ref = first.paymentRef;
    $("run-ref").textContent = run.ref;
    addDelivery("Charge delivered", "charge.succeeded", "Signature checked, stored, queued (202 Accepted)");
    say("The charge is in. HookLedger answered at once and left the rest to the worker.");
    return first;
  }

  async function startRun(scenario) {
    run = { scenario, ref: "", deliveries: [], seen: new Set(), startedAt: Date.now(), lastSendAt: Date.now(), cancelled: false, dupSeen: false, parkedNoted: new Set() };
    runSection.hidden = false;
    again.hidden = true;
    wakingNote.hidden = true;
    entriesBody.replaceChildren();
    stamp.hidden = true;
    delete stamp.dataset.kind;
    amount.textContent = "Nothing on file yet";
    amount.classList.add("empty");
    $("run-ref").textContent = "";
    for (const name of ["checked", "queued", "worker", "ledger"]) setStop(name, null, "");
    setStop("checked", "active", "Sending");
    setChoicesDisabled(true, scenario);
    say("Sending the sample event.");
    runSection.scrollIntoView({ behavior: "smooth", block: "start" });

    try {
      if (scenario === "charge") {
        await chargeRun();
        await poll(allSettled);
        say("Done. One charge, recorded once, and the payment is marked paid.");
      } else if (scenario === "duplicate") {
        await chargeRun();
        await sleep(1200);
        const second = await send("POST", `/demo/payments/${run.ref}/resend`);
        run.dupSeen = true;
        addDelivery(
          "The same charge, delivered again",
          "charge.succeeded",
          second.result === "duplicate" ? "Recognised as a copy and not stored again (200 OK)" : `Answered: ${second.result}`,
          "dup");
        say("Stripe retries when it isn't sure a webhook landed. The copy was turned away at the door.");
        await poll(allSettled);
        say("Done. Two deliveries, one event in the ledger, and the payment counted once.");
      } else {
        const first = await send("POST", "/demo/payments", { scenario: "refund-first" });
        run.ref = first.paymentRef;
        $("run-ref").textContent = run.ref;
        addDelivery("Refund delivered", "charge.refunded", "Signature checked, stored, queued (202 Accepted)");
        say("The refund arrived first. Watch what the worker does with a refund for a payment it has never seen.");
        const startedWaiting = Date.now();
        await poll((view) => view.events.some((e) => e.status !== "Pending") || Date.now() - startedWaiting > LATE_CHARGE_AFTER_MS);
        if (run.cancelled) return;
        say("Now the charge turns up, late.");
        await sleep(1500);
        await send("POST", `/demo/payments/${run.ref}/charge`);
        addDelivery("Charge delivered, late", "charge.succeeded", "Signature checked, stored, queued (202 Accepted)");
        await poll((view) => allSettled(view) && view.payment && view.payment.status === "Refunded");
        say("Done. The charge was applied, then the waiting refund. The payment ends up refunded, as it should.");
      }
    } catch (error) {
      say(error.status === 429 || error.status === 503 ? error.message : `Something went wrong: ${error.message}`);
      setStop("checked", null, "");
    } finally {
      setChoicesDisabled(false);
      again.hidden = false;
    }
  }

  for (const choice of choices) {
    choice.addEventListener("click", () => startRun(choice.dataset.scenario));
  }

  again.addEventListener("click", () => {
    if (run) run.cancelled = true;
    document.querySelector(".try").scrollIntoView({ behavior: "smooth", block: "start" });
  });
})();
