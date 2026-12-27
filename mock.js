// Preview only: stands in for the server. ?wake=1 makes the first event slow.
(() => {
  const slow = new URLSearchParams(location.search).has("wake");
  const db = {}; let first = true;
  const j = (o, s = 200) => new Response(JSON.stringify(o), { status: s, headers: { "Content-Type": "application/json", Date: new Date().toUTCString() } });
  const add = (d, type) => { const wait = slow && first ? 14000 : 2500; first = false; const now = Date.now();
    d.events.push({ eventId: `evt_demo_${d.id}_${type === "charge.refunded" ? "refund" : "charge"}`, type, status: "Pending", attempts: 0, receivedAt: new Date(now).toISOString(), processedAt: null, note: null });
    const e = d.events.at(-1);
    setTimeout(() => { e.attempts++; if (type === "charge.refunded" && !d.payment) { e.status = "Parked"; return; }
      e.status = "Applied"; e.processedAt = new Date().toISOString(); d.payment = { status: "Paid", amountMinor: 4200, refundedMinor: 0 };
      const p = d.events.find((x) => x.status === "Parked"); if (p) { p.attempts++; p.status = "Applied"; p.processedAt = new Date().toISOString(); d.payment = { status: "Refunded", amountMinor: 4200, refundedMinor: 4200 }; } }, wait); };
  window.fetch = async (path, o = {}) => { await new Promise((r) => setTimeout(r, 250));
    const m = path.match(/demo\/payments\/?([^/]*)\/?(.*)/);
    if (o.method === "POST" && !m[1]) { const s = JSON.parse(o.body).scenario; const id = "9f3c1a77b20e4d58"; const d = db["ch_demo_" + id] = { id, events: [], payment: null }; add(d, s === "charge" ? "charge.succeeded" : "charge.refunded"); return j({ paymentRef: "ch_demo_" + id, result: "accepted" }); }
    const d = db[m[1]];
    if (m[2] === "resend") return j({ paymentRef: m[1], result: "duplicate" });
    if (m[2] === "charge") { add(d, "charge.succeeded"); return j({ paymentRef: m[1], result: "accepted" }); }
    return j({ paymentRef: m[1], payment: d.payment, events: structuredClone(d.events) }); };
})();
