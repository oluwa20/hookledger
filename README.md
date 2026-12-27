# HookLedger

A small .NET 10 service that makes payment webhooks safe to trust.
It verifies Stripe and Lemon Squeezy signatures, ignores duplicates,
puts out-of-order events back in order, and keeps a ledger you can replay.

[![CI](https://github.com/oluwa20/hookledger/actions/workflows/ci.yml/badge.svg)](https://github.com/oluwa20/hookledger/actions/workflows/ci.yml)
[![Deploy](https://github.com/oluwa20/hookledger/actions/workflows/deploy.yml/badge.svg)](https://github.com/oluwa20/hookledger/actions/workflows/deploy.yml)
[![CodeQL](https://github.com/oluwa20/hookledger/actions/workflows/codeql.yml/badge.svg)](https://github.com/oluwa20/hookledger/actions/workflows/codeql.yml)

**[Try the live demo](https://ca-hookledger-api-dev.mangowave-fd6407b7.germanywestcentral.azurecontainerapps.io/)**:
send a sample payment, a duplicate, or a refund that arrives before its charge,
and watch each one go through the real pipeline on Azure. The first run after a
quiet spell can take up to a minute while the worker wakes from zero.

[![The demo page: one $42 payment is recorded as $84 without HookLedger and as $42 with it](docs/demo.png)](https://ca-hookledger-api-dev.mangowave-fd6407b7.germanywestcentral.azurecontainerapps.io/)

**[Open the API in Swagger](https://ca-hookledger-api-dev.mangowave-fd6407b7.germanywestcentral.azurecontainerapps.io/swagger/index.html)**:
every endpoint with its examples and answers. The demo ones run live from the page, with no key.

**What it shows:** webhook signature checks, idempotency and out-of-order
handling done properly; tests at three levels including real PostgreSQL in
containers; Bicep infrastructure with what-if on pull requests; GitHub Actions
deploying to Azure Container Apps over OIDC with no stored credentials; a
prod gate with automatic rollback; managed identity everywhere; and
OpenTelemetry traces that follow one event from the HTTP request, through the
queue, to the database. It runs inside Azure's free allowances, including the
12-month free PostgreSQL server.

## The demo

The
[live demo page](https://ca-hookledger-api-dev.mangowave-fd6407b7.germanywestcentral.azurecontainerapps.io/)
is the app's own home page. It shows two sets of records side by side: what a shop
would keep if it trusted every message, and what HookLedger keeps. The second one is
live. The server builds each sample Stripe event, signs it with the real secret and
sends it through the same intake as a real webhook, so the secret never reaches the
browser. Visitors can only read the demo payments, each visitor gets a few sends a
minute, everyone together gets 500 an hour, and demo rows are deleted after an
hour.

From a terminal, [`scripts/demo.sh`](scripts/demo.sh) sends a refund before its charge, then
the charge, then a retry of the charge. Real output from the local stack:

```text
1. Refund of $10 arrives first (its charge hasn't been seen yet)
{"status":"accepted","key":"stripe:evt_demo_1797676451_refund"}  -> HTTP 202

   The worker parks it until the charge exists:
{ "status": "NotYetSeen",
  "events": [ { "eventType": "charge.refunded", "status": "Parked", "attempts": 1,
                "note": "Refund arrived before its payment." } ] }

2. The $25 charge arrives
{"status":"accepted","key":"stripe:evt_demo_1797676451_charge"}  -> HTTP 202

3. Stripe retries the same charge event
{"status":"duplicate","key":"stripe:evt_demo_1797676451_charge"}  -> HTTP 200

4. Waiting for the worker...
{ "status": "PartiallyRefunded", "amountMinor": 2500, "refundedMinor": 1000,
  "events": [ { "eventType": "charge.refunded",  "status": "Applied", "attempts": 2 },
              { "eventType": "charge.succeeded", "status": "Applied", "attempts": 1 } ] }
```

The refund waited, the charge was applied, the parked refund followed it, and
the retry changed nothing. Against Azure, pass the API address:
`./scripts/demo.sh https://<api-host>`.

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
         -> PostgreSQL ledger -> Replay and query endpoints
```

The full diagram, the path of one event, and how identity and secrets work
are in [`docs/architecture.md`](docs/architecture.md). Two decisions are
written up: [Storage queues over Service Bus](docs/decisions/0001-storage-queues-over-service-bus.md)
and [Container Apps over App Service or Functions](docs/decisions/0002-container-apps.md).

## The API

[Swagger UI](https://ca-hookledger-api-dev.mangowave-fd6407b7.germanywestcentral.azurecontainerapps.io/swagger/index.html)
is part of the app at `/swagger`, over an OpenAPI 3.1 document at `/openapi/v1.json`.
The document is generated from the endpoints themselves, so it can't drift from the
code, and a test checks that the demo page lists the same endpoints.

| Endpoint | Use | Who can call it |
| --- | --- | --- |
| `POST /demo/payments` | Send a sample payment | Anyone, rate limited |
| `GET /demo/payments/{paymentRef}` | See where a sample payment stands | Anyone, rate limited |
| `POST /demo/payments/{paymentRef}/resend` | Send the same event again | Anyone, rate limited |
| `POST /demo/payments/{paymentRef}/charge` | Send the late charge of a refund-first run | Anyone, rate limited |
| `POST /webhooks/{provider}` | Receive a Stripe or Lemon Squeezy webhook | The provider, by signature |
| `GET /admin/payments/{provider}/{paymentRef}` | A payment's state and every event behind it | Admin key |
| `GET /admin/events?status=parked` | Recent events, by status | Admin key |
| `POST /admin/events/{id}/replay` | Send an event back through processing | Admin key |
| `GET /healthz`, `GET /readyz` | Liveness and readiness probes | Azure, and anyone |

For the admin endpoints, press **Authorize** in Swagger and enter the key. The page
never contains it and doesn't keep it.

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

## Processing and ordering

After intake stores an event, it puts the event's id on a Storage queue. The
worker reads the queue and applies the event to a `Payments` table.

- **Order doesn't matter.** A refund that arrives before its charge is parked
  and retried with backoff (1, 2, 4 ... minutes, up to an hour). When the charge
  is applied, anything parked for that payment is applied straight after it.
- **Same result in any order.** Refund events carry the running total refunded,
  so the ledger keeps the larger figure; an older partial refund arriving late
  can't lower it. A second "paid" for the same payment changes nothing.
- **Nothing gets lost.** If the queue is down when an event arrives, the event
  is still stored and the provider gets its success. A sweep every 30 seconds
  picks up events that were never queued and parked events that are due.
- **Poison messages stop.** A message that fails five times marks its event
  `Failed` instead of looping forever.
- **Concurrent workers are safe.** Each payment row has a concurrency token, so
  two workers can't overwrite each other; the loser's message is retried.

Handled events: Stripe `charge.succeeded`, `charge.refunded`,
`charge.dispute.created`; Lemon Squeezy `order_created`, `order_refunded`.
Anything else is kept as received and marked `Ignored`.

### Admin endpoints

Send the key from `Admin:ApiKey` in an `X-Admin-Key` header, or through
Swagger's Authorize button. With no key set, these endpoints return 404.
(Entra ID sign-in is on the list below.)

## CI

[`.github/workflows/ci.yml`](.github/workflows/ci.yml) runs on every push and pull request:

1. **Build and test:** restore, a formatting check, a Release build with
   warnings as errors, then all tests, including the Testcontainers suite on
   real PostgreSQL and Azurite. Coverage is written to the run summary, and
   the test results and HTML coverage report are kept as an artifact.
2. **Images:** builds the API and worker images. On `main` only, they are
   pushed to GitHub Container Registry as
   `ghcr.io/oluwa20/hookledger-api` and `ghcr.io/oluwa20/hookledger-worker`,
   tagged with the full commit SHA (and `main`), so a deploy can promote the
   exact build that was tested.
3. **Bicep:** lint and compile on every push.

[`codeql.yml`](.github/workflows/codeql.yml) scans the C# code and the
workflows on every push and weekly, and [Dependabot](.github/dependabot.yml)
opens grouped weekly updates for NuGet packages, Actions and base images.

## Deploy to Azure

Infrastructure is Bicep in [`infra/`](infra): one resource group per
environment, with Container Apps for the API and worker, Azure Database for
PostgreSQL (a Burstable B1ms flexible server, inside the 12-month free offer),
a Storage queue, Key Vault, Log Analytics and Application Insights.
One user-assigned managed identity reaches the database, the queue and Key
Vault, so the app holds no connection passwords: it signs in to PostgreSQL
with a Microsoft Entra token, and password sign-in is turned off.

- **Deploy** ([`deploy.yml`](.github/workflows/deploy.yml)) runs after CI
  passes on `main`. It signs in to Azure with OIDC (no stored credential),
  deploys the Bicep with the image tag CI just pushed, runs migrations as a
  Container Apps job, then sends a signed test event and waits for the
  ledger to show it as paid.
- **Build once, promote.** Dev deploys first. Prod gets the same image tag,
  but only after a required reviewer approves it in the `prod` environment.
- **Rollback.** If the migration or the smoke test fails, the job puts the
  previous images back by itself. Deploying an older commit SHA by hand rolls
  back on purpose. Migrations only add to the schema, so older images keep
  working. See the [runbook](docs/runbook.md).
- **What-if** ([`infra-plan.yml`](.github/workflows/infra-plan.yml)) posts
  the Bicep preview on every pull request that changes `infra/`.
- **Scale to zero.** The API scales on HTTP and the worker on queue length.
  An event parked for later is woken by a hidden queue message timed for when
  it is due, so the worker doesn't have to stay up to poll.

Both deploy workflows skip themselves until the one-time setup in
[`docs/azure-setup.md`](docs/azure-setup.md) is done. To remove everything:
`./scripts/teardown.sh rg-hookledger-dev`.

## Observability

The API and worker export OpenTelemetry traces and metrics to Application
Insights. The queue message carries the W3C trace id, so one trace shows the
intake request, the queue hop and the ledger write together.

- **Metrics:** `hookledger.webhooks.received` (by provider and result) and
  `hookledger.events.processed` (by outcome: applied, parked, ignored, failed).
- **Saved queries** under Logs > Queries > HookLedger: intake by provider and
  result, each event from intake to ledger with its latency, and worker outcomes.
- **Alert:** an optional email when an event is marked failed (`ALERT_EMAIL`).
- **Probes:** `/healthz` (liveness) and `/readyz` (signing secrets loaded).
  Neither touches the database, so probes add no load to it.

## Stack

.NET 10, ASP.NET Core minimal APIs, OpenAPI with Swagger UI, EF Core with Npgsql, Azure Container Apps,
Azure Database for PostgreSQL, Azure Storage queues, Key Vault, managed identity,
Application Insights (OpenTelemetry), Bicep, GitHub Actions.

## Run it locally

Needs the .NET 10 SDK and Docker Desktop.

```bash
cp .env.example .env          # then set your own local password and signing secrets
docker compose up --build     # API on http://localhost:8080, creates the database
dotnet test                   # all tests; the container tests need Docker running
```

Without Docker, point the container tests at a PostgreSQL and a queue you
already run (the test database is dropped and rebuilt):
`HOOKLEDGER_TEST_POSTGRES="Host=localhost;Database=hookledger_test;Username=postgres;Password=..."`
and `HOOKLEDGER_TEST_QUEUE=<Azurite connection string>`.

Coverage the same way CI collects it:

```bash
dotnet tool restore
dotnet test -c Release --results-directory TestResults --coverage --coverage-output-format cobertura
dotnet reportgenerator "-reports:TestResults/*.cobertura.xml" -targetdir:coverage -reporttypes:Html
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

`GET /healthz` returns 200 and never touches the database.
`GET /` is the demo page and `GET /swagger` the API docs.

## Repository layout

```text
src/HookLedger.Api      intake, query and demo endpoints; the demo page in wwwroot
src/HookLedger.Worker   queue consumer and ordering logic
src/HookLedger.Data     EF Core ledger, migrations, queue, processing
src/HookLedger.Domain   events, signatures, parsers, payment rules; no framework code
tests/HookLedger.UnitTests         rules, signatures and parsers
tests/HookLedger.IntegrationTests  the API on in-memory SQLite, queue faked
tests/HookLedger.ContainerTests    PostgreSQL and Azurite via Testcontainers
infra/                             Bicep: main.bicep and one module per resource
scripts/                           demo, smoke test and teardown
docs/                              architecture, decisions, Azure setup, runbook
```

## Roadmap

- [x] Block 1: solution skeleton, Dockerfiles, local stack
- [x] Block 2: webhook intake with signature checks and dedupe
- [x] Block 3: queue processing, ordering, replay, Testcontainers tests
- [x] Block 4: GitHub Actions CI, image pushed to GHCR
- [x] Block 5: Bicep infrastructure with what-if on pull requests
- [x] Block 6: deploy to Azure with OIDC, migrations job, smoke test
- [x] Block 7: prod behind an approval, build once and promote, rollback
- [x] Block 8: OpenTelemetry traces across the queue, saved queries, alert
- [x] Block 9: Dependabot, CodeQL, architecture diagram, decision records
- [x] Block 10: demo script, runbook, finished README
- [x] Block 11: free PostgreSQL in place of Azure SQL, public demo page
- [x] Block 12: OpenAPI document and Swagger UI, endpoints on the demo page

## What I'd add next

- Entra ID sign-in for the admin endpoints in place of the shared key.
- More providers (Paddle, PayPal) behind the same intake.
- A small page listing parked and failed events with a replay button.

## Cost

Designed to run inside Azure free allowances: Container Apps scales to zero,
log ingestion is capped at 0.1 GB a day, and the database is one Burstable
B1ms PostgreSQL flexible server with 32 GB of storage, no high availability and
no geo-redundant backup, which is what Azure free accounts and Azure for
Students include free for 12 months (750 hours a month). The live dev
environment runs on Azure for Students; its server is in Denmark East because
Germany West Central doesn't offer PostgreSQL to student subscriptions. The
setup guide adds a $1 budget alert as a tripwire.
