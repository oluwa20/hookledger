# Runbook

## Roll back a bad deploy

The deploy workflow rolls back by itself: if the migration job or the smoke test fails after
the apps changed, it puts the previous images back and the run shows "Rolled back".

To roll back on purpose to a known-good build:

1. Find the commit SHA of the last good deploy (Actions > Deploy, or the `main` history).
2. Actions > Deploy > Run workflow, and paste that SHA into `image-tag`.
3. It redeploys dev, then waits for your approval before prod.

Faster, images only, without touching infrastructure:

```bash
az containerapp update -n ca-hookledger-api-prod  -g rg-hookledger-prod --image ghcr.io/oluwa20/hookledger-api:<sha>
az containerapp update -n ca-hookledger-worker-prod -g rg-hookledger-prod --image ghcr.io/oluwa20/hookledger-worker:<sha>
```

Migrations only add to the schema (new tables and nullable columns first, removals in a later
release), so an older image still runs against the newer database.

## An event is marked Failed

```bash
curl -H "X-Admin-Key: $ADMIN_API_KEY" "$API_URL/admin/events?status=failed"
```

Read its `note`. Once the cause is fixed (often a deploy), send it through again:

```bash
curl -X POST -H "X-Admin-Key: $ADMIN_API_KEY" "$API_URL/admin/events/<id>/replay"
```

If `ALERT_EMAIL` is set, a failed event also sends an alert email within about 15 minutes.

## Follow one event

In the portal: the Log Analytics workspace > Logs > Queries > HookLedger >
"Each event from intake to ledger". Each row is one webhook with its outcome and the seconds it
took to reach the ledger. Paste its `OperationId` into Application Insights > Transaction
search to see the request, the queue hop and the ledger write as one trace.

## Slow first request

Expected after a quiet spell. The API and worker start from zero; the worker's scale rule looks
at the queue every 30 seconds, so the first event can take up to a minute to reach the ledger.
Providers retry webhooks, so nothing is lost.

## Rotate a signing secret

Update the secret in the GitHub environment (`dev` or `prod`), then run Deploy. Bicep writes
the new version to Key Vault. Container Apps checks Key Vault references periodically (about
every 30 minutes); to pick it up at once, restart the revision:

```bash
az containerapp revision restart -n ca-hookledger-api-dev -g rg-hookledger-dev \
  --revision $(az containerapp show -n ca-hookledger-api-dev -g rg-hookledger-dev --query properties.latestRevisionName -o tsv)
```

When you roll a secret in Stripe you can keep the old one working for a while, and Stripe signs
with both. HookLedger accepts any matching `v1` signature, so there is no gap.
