# HookLedger

A small .NET 10 service that makes payment webhooks safe to trust.
It verifies Stripe and Lemon Squeezy signatures, ignores duplicates,
puts out-of-order events back in order, and keeps a ledger you can replay.

> Status: block 2 of 10. Webhook intake works end to end: signatures are
> checked, every event is stored once, and retries are recognised. Processing,
> CI/CD and the Azure deployment land over the next blocks; see the roadmap.

## Why

Payment providers retry webhooks and don't promise order. A refund can arrive
before its charge, and the same event can arrive three times. I hit both in
production on SaaS checkout flows. HookLedger is the pattern I now use, built
end to end on Azure.

## How it works

```text
Provider -> Intake API (signature check, dedupe on event id)
         -> Storage queue
         -> Worker (orders events per customer, retries, parks early arrivals)
         -> Azure SQL ledger -> Replay and query endpoints
```

## Webhook intake

`POST /webhooks/stripe` and `POST /webhooks/lemonsqueezy` read the raw body,
check the signature over those exact bytes, and store the event once.

| Response | When |
| --- | --- |
| 202 Accepted | New event, stored in the ledger |
| 200 OK `duplicate` | A retry of an event already stored |
| 401 Unauthorized | Signature missing, wrong, or (Stripe) older than five minutes |
| 400 Bad Request | Signed correctly but not a readable event |
| 404 Not Found | Unknown provider |
| 503 Service Unavailable | No signing secret configured for that provider |

- **Stripe:** HMAC-SHA256 of `timestamp.body` from the `Stripe-Signature` header,
  compared in constant time. Several `v1` values are accepted while a secret is
  being rolled. Dedupe uses Stripe's event id.
- **Lemon Squeezy:** HMAC-SHA256 of the body from the `X-Signature` header.
  Lemon Squeezy sends no event id, so HookLedger builds one from the event
  name, the resource and its `updated_at` time. A retry gets the same id; a
  real later change doesn't.
- **Duplicates:** checked first, then enforced by a unique index on
  (provider, event id), so two retries racing each other still store one row.

## Stack

.NET 10, ASP.NET Core minimal APIs, EF Core, Azure Container Apps,
Azure SQL Database, Azure Storage queues, Key Vault, managed identity,
Application Insights (OpenTelemetry), Bicep, GitHub Actions.

## Run it locally

Needs the .NET 10 SDK and Docker Desktop.

```bash
cp .env.example .env          # then set your own local password and signing secrets
docker compose up --build     # API on http://localhost:8080, creates the database
dotnet test                   # unit and integration tests
```

To send real test events, use the Stripe CLI
(`stripe listen --forward-to localhost:8080/webhooks/stripe`, then put the
`whsec_...` secret it prints in `.env`), or a Lemon Squeezy test-mode webhook
pointed at a tunnel to port 8080.

Running the API outside Docker, keep secrets in user-secrets, not in files:

```bash
dotnet user-secrets --project src/HookLedger.Api set "Webhooks:Stripe:SigningSecret" "<secret>"
dotnet user-secrets --project src/HookLedger.Api set "Webhooks:LemonSqueezy:SigningSecret" "<secret>"
```

Schema changes are EF Core migrations in `src/HookLedger.Data/Migrations`
(`dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/HookLedger.Data`).

`GET /healthz` returns 200 and never touches the database, so the Azure SQL
free tier can auto-pause.

## Repository layout

```text
src/HookLedger.Api      intake and query endpoints
src/HookLedger.Worker   queue consumer and ordering logic
src/HookLedger.Data     EF Core ledger, migrations, dedupe
src/HookLedger.Domain   events, signature checks, parsers; no framework code
tests/                  unit and integration tests
```

## Roadmap

- [x] Block 1: solution skeleton, Dockerfiles, local stack
- [x] Block 2: webhook intake with signature checks and dedupe
- [ ] Block 3: queue processing, ordering, replay, Testcontainers tests
- [ ] Block 4: GitHub Actions CI, image pushed to GHCR
- [ ] Block 5: Bicep infrastructure with what-if on pull requests
- [ ] Block 6: first deploy to Azure with OIDC
- [ ] Block 7: dev and prod environments, migrations job, rollback
- [ ] Block 8: OpenTelemetry, App Insights queries and alerts
- [ ] Block 9: Key Vault, Entra auth to SQL, Dependabot, CodeQL
- [ ] Block 10: demo, teardown script, write-up

## Cost

Designed to run inside Azure free allowances: Container Apps scales to zero,
Azure SQL uses the free tier with auto-pause, and log ingestion is capped.
