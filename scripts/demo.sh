#!/usr/bin/env bash
# The HookLedger story in four requests, against a local stack or a deployed one:
#   1. a refund arrives before its charge   -> accepted, parked
#   2. the charge arrives                   -> accepted, paid, and the parked refund is applied
#   3. Stripe retries the charge            -> 200 duplicate, nothing changes
#   4. the payment's state and every event behind it
#
#   STRIPE_WEBHOOK_SECRET=whsec_... ADMIN_API_KEY=... ./scripts/demo.sh [api-url]
#
# The api-url defaults to the docker compose stack on http://localhost:8080.
set -euo pipefail

api_url="${1:-http://localhost:8080}"
: "${STRIPE_WEBHOOK_SECRET:?set STRIPE_WEBHOOK_SECRET}"
: "${ADMIN_API_KEY:?set ADMIN_API_KEY}"

run=$(date +%s)
charge="ch_demo_${run}"
bold=$(tput bold 2>/dev/null || true)
plain=$(tput sgr0 2>/dev/null || true)

event() { # event-id type amount-refunded
  printf '{"id":"%s","object":"event","type":"%s","created":%s,"data":{"object":{"id":"%s","object":"charge","amount":2500,"amount_refunded":%s,"currency":"usd","customer":"cus_demo"}}}' \
    "$1" "$2" "$run" "$charge" "$3"
}

send() { # title body
  local timestamp signature
  timestamp=$(date +%s)
  signature=$(printf '%s.%s' "$timestamp" "$2" | openssl dgst -sha256 -hmac "$STRIPE_WEBHOOK_SECRET" -hex | sed 's/^.* //')
  echo "${bold}$1${plain}"
  curl -sS --max-time 120 -w '  -> HTTP %{http_code}\n' \
    -X POST "$api_url/webhooks/stripe" \
    -H 'Content-Type: application/json' \
    -H "Stripe-Signature: t=${timestamp},v1=${signature}" \
    --data "$2"
  echo
}

show() {
  curl -sS --max-time 30 -H "X-Admin-Key: $ADMIN_API_KEY" "$api_url/admin/payments/stripe/$charge" \
    | { command -v jq >/dev/null && jq . || cat; }
}

send "1. Refund of \$10 arrives first (its charge hasn't been seen yet)" "$(event "evt_demo_${run}_refund" charge.refunded 1000)"
echo "${bold}   The worker parks it until the charge exists:${plain}"
for _ in $(seq 1 20); do
  state=$(curl -sS --max-time 30 -H "X-Admin-Key: $ADMIN_API_KEY" "$api_url/admin/payments/stripe/$charge" || true)
  if grep -q '"status":"Parked"' <<<"$state"; then break; fi
  sleep 2
done
show
echo

send "2. The \$25 charge arrives" "$(event "evt_demo_${run}_charge" charge.succeeded 0)"
send "3. Stripe retries the same charge event" "$(event "evt_demo_${run}_charge" charge.succeeded 0)"

echo "${bold}4. Waiting for the worker...${plain}"
for _ in $(seq 1 20); do
  state=$(curl -sS --max-time 30 -H "X-Admin-Key: $ADMIN_API_KEY" "$api_url/admin/payments/stripe/$charge" || true)
  if grep -q '"refundedMinor":1000' <<<"$state"; then break; fi
  sleep 3
done
show
