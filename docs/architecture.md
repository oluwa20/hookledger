# Architecture

```mermaid
flowchart LR
    subgraph Providers
        S[Stripe]
        L[Lemon Squeezy]
        V["Demo page visitor"]
    end

    subgraph Azure["Azure resource group (one per environment)"]
        direction LR
        API["Intake API<br/>Container App, scales 0-1 on HTTP"]
        Q[("Storage queue<br/>webhooks")]
        W["Worker<br/>Container App, scales 0-1 on queue length"]
        J["Migration job<br/>Container Apps job"]
        DB[("Azure Database for PostgreSQL<br/>Burstable B1ms, free for 12 months")]
        KV["Key Vault<br/>signing secrets, admin key"]
        MI["Managed identity"]
        AI["Application Insights<br/>+ Log Analytics"]
    end

    S -- signed webhook --> API
    L -- signed webhook --> API
    V -- "sample event, signed on the server" --> API
    API -- "store once (dedupe)" --> DB
    API -- "id + trace id" --> Q
    Q --> W
    W -- "apply in order, park early events" --> DB
    W -. "hidden wake-up message<br/>for parked events" .-> Q
    J -- "EF Core migrations" --> DB
    KV -. secrets .-> API
    MI -. "Entra auth, no passwords" .-> DB
    MI -.-> Q
    MI -.-> KV
    API -. OpenTelemetry .-> AI
    W -. OpenTelemetry .-> AI

    subgraph GitHub
        CI["CI: build, test, Bicep lint,<br/>images to GHCR"]
        D["Deploy: OIDC, Bicep, migrate,<br/>smoke test, rollback"]
    end
    CI --> D
    D -- "dev, then prod after approval" --> Azure
```

## The path of one event

1. A provider posts a webhook. The API checks the signature over the raw bytes and stores the
   event. A unique index on (provider, event id) makes retries a no-op: they get 200 `duplicate`.
2. The API queues the row id together with the W3C trace id of the request, then returns 202.
   If the queue is down, the event is still stored and a sweep picks it up.
3. The worker reads the message, continues the same trace, and applies the event to the
   `Payments` table. Payment rules are order-independent: a refund carries the running total, a
   second "paid" changes nothing.
4. A refund that arrives before its charge is parked with a backoff time, and a hidden queue
   message is sent to show up exactly then. That lets the worker scale to zero in between; the
   30-second sweep is only a safety net.
5. In Application Insights, the request, the queue hop and the ledger write show as one trace.

## The public demo

The API's home page lets anyone send sample events. The browser only asks for a kind of run;
the server builds the Stripe event, signs it with the real secret and passes it to the same
intake as a real webhook, so the secret and the admin key never leave the server. Visitors can
read only `ch_demo_...` payments. Each visitor gets a few sends a minute (keyed on the last
`X-Forwarded-For` address, which Container Apps ingress sets), all visitors together get 500
events an hour, and demo rows are deleted after an hour. The page loads only its own script
and styles under a strict content security policy.

## Identity and secrets

- One user-assigned managed identity per environment. It is the PostgreSQL server's Entra
  admin and signs in with a Microsoft Entra token (password sign-in is off), has Storage Queue Data Contributor on the account (shared keys are
  off), and Key Vault Secrets User on the vault.
- The signing secrets and the admin key live in Key Vault. Container Apps reads them through
  Key Vault references (versionless), so a new secret version reaches the app without a redeploy.
- GitHub Actions signs in with OIDC. Azure trusts tokens for this repository's `dev` and
  `prod` environments and its pull requests, and nothing else.

## Decisions

- [0001: Storage queues instead of Service Bus](decisions/0001-storage-queues-over-service-bus.md)
- [0002: Container Apps instead of App Service or Functions](decisions/0002-container-apps.md)
