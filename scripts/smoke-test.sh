#!/usr/bin/env bash
# Sends one signed Stripe test event to a deployed HookLedger and waits until the worker has
# applied it to the ledger. Proves intake, the queue, the worker and the database end to end.
#
#   STRIPE_WEBHOOK_SECRET=whsec_... ADMIN_API_KEY=... ./scripts/smoke-test.sh https://<api-host>
#
# The first request can take a minute or two: the API, the worker and the free-tier database
# all start from zero.
set -euo pipefail

api_url="${1:?usage: smoke-test.sh <api-url>}"
: "${STRIPE_WEBHOOK_SECRET:?set STRIPE_WEBHOOK_SECRET}"
: "${ADMIN_API_KEY:?set ADMIN_API_KEY}"

run="${GITHUB_RUN_ID:-local}-$(date +%s)"
event_id="evt_smoke_${run}"
charge_id="ch_smoke_${run}"
body=$(printf '{"id":"%s","object":"event","type":"charge.succeeded","created":%s,"data":{"object":{"id":"%s","object":"charge","amount":100,"amount_refunded":0,"currency":"usd","customer":"cus_smoke"}}}' \
  "$event_id" "$(date +%s)" "$charge_id")

echo "Waiting for $api_url/healthz"
for _ in $(seq 1 30); do
  if curl -fsS --max-time 30 "$api_url/healthz" > /dev/null; then break; fi
  sleep 5
done
curl -fsS --max-time 30 "$api_url/healthz" > /dev/null

timestamp=$(date +%s)
signature=$(printf '%s.%s' "$timestamp" "$body" | openssl dgst -sha256 -hmac "$STRIPE_WEBHOOK_SECRET" -hex | sed 's/^.* //')

echo "Posting $event_id"
status=$(curl -sS -o /dev/null -w '%{http_code}' --max-time 120 --retry 3 --retry-all-errors \
  -X POST "$api_url/webhooks/stripe" \
  -H 'Content-Type: application/json' \
  -H "Stripe-Signature: t=${timestamp},v1=${signature}" \
  --data "$body")
if [ "$status" != "202" ]; then
  echo "Expected 202 Accepted, got $status"
  exit 1
fi

echo "Waiting for the worker to apply $charge_id"
for _ in $(seq 1 30); do
  payment=$(curl -sS --max-time 30 -H "X-Admin-Key: $ADMIN_API_KEY" "$api_url/admin/payments/stripe/$charge_id" || true)
  if grep -q '"status":"Paid"' <<<"$payment"; then
    echo "Applied: $payment"
    exit 0
  fi
  sleep 10
done

echo "The event was accepted but not applied within 5 minutes. Last answer: ${payment:-none}"
exit 1
