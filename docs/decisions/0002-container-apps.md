# 0002: Container Apps instead of App Service or Functions

Status: accepted, December 2026

## Context

The API and the worker need to run somewhere cheap that can sit idle most of the day, run
background work, and be deployed from the same image CI tested.

## Options

- **App Service:** simple, but the free tier has no always-on or containers worth using, and
  paid plans bill every hour whether or not traffic arrives.
- **Azure Functions (consumption):** scales to zero and has queue triggers, but it would split
  the code into a Functions-shaped worker and makes the "same image everywhere" story harder.
- **Container Apps (consumption):** runs ordinary containers, scales to zero on HTTP or on queue
  length through KEDA, has jobs for one-off tasks like migrations, and a monthly free grant.

## Decision

Container Apps, consumption profile, one environment per resource group. The API scales 0 to 1
on HTTP, the worker 0 to 1 on queue length, and migrations run as a manual job using the API
image with `--migrate-only`.

## Consequences

- Idle cost is near zero. The first request after a quiet spell waits for a cold start, and the
  worker for its next queue check (every 30 seconds); both are fine for webhooks, which providers retry.
  (The database was first Azure SQL's serverless free offer, which auto-pauses; it is now a
  free-tier PostgreSQL flexible server, because the student subscription's regions had no free
  Azure SQL offer.)
- The same image runs locally (docker compose), in tests (Testcontainers), and in each
  environment, tagged with the commit SHA. Rollback is putting the previous tag back.
- Single revision mode keeps rollouts simple. Blue-green with traffic splitting is possible
  later by switching to multiple revision mode.
- Max replicas are 1 to stay inside the free grant; the code is safe with more (concurrency
  tokens on payment rows), so raising the limit is a config change.
