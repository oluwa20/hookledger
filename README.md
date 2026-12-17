# HookLedger

A small .NET 10 service that makes payment webhooks safe to trust.
It verifies Stripe and Lemon Squeezy signatures, ignores duplicates,
puts out-of-order events back in order, and keeps a ledger you can replay.

> Status: block 1 of 10 (skeleton). Intake, processing, CI/CD and the Azure
> deployment land over the next blocks; see the roadmap below.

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

## Stack

.NET 10, ASP.NET Core minimal APIs, EF Core, Azure Container Apps,
Azure SQL Database, Azure Storage queues, Key Vault, managed identity,
Application Insights (OpenTelemetry), Bicep, GitHub Actions.

## Run it locally

Needs the .NET 10 SDK and Docker Desktop.

```bash
cp .env.example .env          # then set your own local SQL password
docker compose up --build     # API on http://localhost:8080
dotnet test                   # unit and integration tests
```

`GET /healthz` returns 200 and never touches the database, so the Azure SQL
free tier can auto-pause.

## Repository layout

```text
src/HookLedger.Api      intake and query endpoints
src/HookLedger.Worker   queue consumer and ordering logic
src/HookLedger.Domain   ledger model, no framework code
tests/                  unit and integration tests
```

## Roadmap

- [x] Block 1: solution skeleton, Dockerfiles, local stack
- [ ] Block 2: webhook intake with signature checks and dedupe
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
