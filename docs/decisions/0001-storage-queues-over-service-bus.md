# 0001: Storage queues instead of Service Bus

Status: accepted, December 2026

## Context

Intake has to hand events to the worker without losing any. The obvious Azure choices are
Service Bus and Storage queues. The project has to run inside free allowances, and the worker
should scale to zero.

## Decision

Use an Azure Storage queue. Ordering, deduplication and dead-lettering are done by the
application, not the broker:

- Dedupe is a unique index on (provider, event id) in SQL, so it holds even if a message is
  delivered twice.
- Order is handled by payment rules that give the same result in any order, plus parking of
  events whose payment doesn't exist yet.
- A message that fails five times marks its event `Failed` in the ledger, where it can be found
  and replayed, instead of going to a separate dead-letter queue.
- Delayed retries use the queue's visibility timeout (a hidden message), up to seven days.

## Consequences

- Cost is a few cents a month at demo volume. Service Bus Basic is cheap too, but Standard
  (needed for sessions, which would give ordering) has a monthly base fee.
- No broker-side ordering or duplicate detection, so the application logic above is required.
  That logic is the point of the project and is covered by tests in any order.
- Messages are limited to 64 KB, which is why only the row id and trace id are queued.
- KEDA's `azure-queue` scaler works with the managed identity, so the worker scales to zero
  without a connection string.
- Moving to Service Bus later means replacing `StorageQueueNotifier` and
  `WebhookQueueConsumer`; nothing else knows which queue is used.
