using System.Diagnostics;
using HookLedger.Domain.Ledger;
using HookLedger.Domain.Parsing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HookLedger.Data;

public enum ProcessOutcome
{
    NotFound,
    AlreadyDone,
    NotDue,
    Applied,
    Ignored,
    Parked,
    Failed,
}

/// <summary>
/// Applies stored events to the payment ledger. Safe to run more than once for the same event:
/// finished events are skipped and the payment rules give the same result whatever the order.
/// </summary>
public sealed class LedgerProcessor(LedgerDbContext db, TimeProvider clock, IOptions<LedgerOptions> options, IWebhookNotifier notifier)
{
    private readonly LedgerOptions _options = options.Value;

    /// <summary>
    /// Processes one event. A parked event that isn't due yet is left alone, so an early or
    /// duplicate wake-up message can't use up its retries.
    /// </summary>
    public Task<ProcessOutcome> ProcessAsync(long webhookId, CancellationToken cancellationToken) =>
        ProcessOneAsync(webhookId, force: false, cancellationToken);

    /// <summary>Ids the sweep should process now: pending events that were never queued, and parked events that are due.</summary>
    public async Task<IReadOnlyList<long>> FindDueAsync(int take, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var staleBefore = now - _options.PendingGrace;

        // DateTimeOffset comparisons are evaluated on the client for SQLite, so keep the candidate set small first.
        var candidates = await db.ReceivedWebhooks
            .Where(w => w.Status == WebhookStatus.Pending || w.Status == WebhookStatus.Parked)
            .OrderBy(w => w.Id)
            .Select(w => new { w.Id, w.Status, w.ReceivedAt, w.NextAttemptAt })
            .Take(take * 4)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return candidates
            .Where(w => (w.Status == WebhookStatus.Pending && w.ReceivedAt <= staleBefore)
                || (w.Status == WebhookStatus.Parked && (w.NextAttemptAt is null || w.NextAttemptAt <= now)))
            .Select(w => w.Id)
            .Take(take)
            .ToList();
    }

    /// <summary>Sends an event back through processing, for example after fixing whatever failed it.</summary>
    public async Task<bool> ResetForReplayAsync(long webhookId, CancellationToken cancellationToken)
    {
        var row = await db.ReceivedWebhooks.FindAsync([webhookId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return false;
        }

        row.Status = WebhookStatus.Pending;
        row.Attempts = 0;
        row.NextAttemptAt = null;
        row.LastError = null;
        row.ProcessedAt = null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task MarkFailedAsync(long webhookId, string reason, CancellationToken cancellationToken)
    {
        var row = await db.ReceivedWebhooks.FindAsync([webhookId], cancellationToken).ConfigureAwait(false);
        if (row is null || row.Status is WebhookStatus.Applied or WebhookStatus.Ignored)
        {
            return;
        }

        row.Status = WebhookStatus.Failed;
        row.LastError = Trim(reason);
        row.ProcessedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ProcessOutcome> ProcessOneAsync(long webhookId, bool force, CancellationToken cancellationToken)
    {
        using var activity = HookLedgerTelemetry.Source.StartActivity("apply to ledger");
        activity?.SetTag("hookledger.webhook_id", webhookId);

        var outcome = await ProcessCoreAsync(webhookId, force, cancellationToken).ConfigureAwait(false);

        var outcomeName = outcome.ToString().ToLowerInvariant();
        activity?.SetTag("hookledger.outcome", outcomeName);
        if (outcome == ProcessOutcome.Failed)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Event marked failed");
        }

        if (outcome is not (ProcessOutcome.NotFound or ProcessOutcome.AlreadyDone or ProcessOutcome.NotDue))
        {
            HookLedgerTelemetry.EventsProcessed.Add(1, new KeyValuePair<string, object?>("outcome", outcomeName));
        }

        return outcome;
    }

    private async Task<ProcessOutcome> ProcessCoreAsync(long webhookId, bool force, CancellationToken cancellationToken)
    {
        var row = await db.ReceivedWebhooks.FindAsync([webhookId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ProcessOutcome.NotFound;
        }

        if (row.Status is not (WebhookStatus.Pending or WebhookStatus.Parked))
        {
            return ProcessOutcome.AlreadyDone;
        }

        var now = clock.GetUtcNow();
        if (!force && row.Status == WebhookStatus.Parked && row.NextAttemptAt > now)
        {
            return ProcessOutcome.NotDue;
        }
        row.Attempts++;

        PaymentChange? change;
        try
        {
            change = PaymentChangeReader.Read(row.ToEvent());
        }
        catch (WebhookPayloadException ex)
        {
            Finish(row, WebhookStatus.Failed, now, ex.Message);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ProcessOutcome.Failed;
        }

        if (change is null)
        {
            Finish(row, WebhookStatus.Ignored, now, "Event type doesn't change a payment.");
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ProcessOutcome.Ignored;
        }

        row.PaymentRef = change.PaymentRef;

        var payment = await db.Payments
            .FirstOrDefaultAsync(p => p.Provider == row.Provider && p.PaymentRef == change.PaymentRef, cancellationToken)
            .ConfigureAwait(false);

        var decision = PaymentRules.Decide(payment?.ToSnapshot(), change);

        switch (decision.Kind)
        {
            case DecisionKind.Apply:
                if (payment is null)
                {
                    payment = new Payment { Provider = row.Provider, PaymentRef = change.PaymentRef, Currency = change.Currency };
                    db.Payments.Add(payment);
                }

                payment.Apply(decision.Next!, now);
                Finish(row, WebhookStatus.Applied, now, null);
                break;

            case DecisionKind.Ignore:
                Finish(row, WebhookStatus.Ignored, now, decision.Reason);
                break;

            default:
                Park(row, now, decision.Reason);
                break;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (decision.Kind == DecisionKind.Apply)
        {
            await ReleaseParkedAsync(row, cancellationToken).ConfigureAwait(false);
            return ProcessOutcome.Applied;
        }

        if (decision.Kind == DecisionKind.Ignore)
        {
            return ProcessOutcome.Ignored;
        }

        if (row.Status == WebhookStatus.Failed)
        {
            return ProcessOutcome.Failed;
        }

        await WakeWhenDueAsync(row, now, cancellationToken).ConfigureAwait(false);
        return ProcessOutcome.Parked;
    }

    private async Task WakeWhenDueAsync(ReceivedWebhook row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!_options.RequeueParked || row.NextAttemptAt is not { } due)
        {
            return;
        }

        try
        {
            await notifier.EnqueueAsync(row.Id, due - now, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The event is already saved as parked, and the sweep retries it when it's due,
            // so a failed wake-up message only means a slower retry.
        }
    }

    // An event that was waiting for this payment can go now, oldest first.
    private async Task ReleaseParkedAsync(ReceivedWebhook applied, CancellationToken cancellationToken)
    {
        var waiting = await db.ReceivedWebhooks
            .Where(w => w.Provider == applied.Provider && w.PaymentRef == applied.PaymentRef && w.Status == WebhookStatus.Parked)
            .OrderBy(w => w.Id)
            .Select(w => w.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var id in waiting)
        {
            await ProcessOneAsync(id, force: true, cancellationToken).ConfigureAwait(false);
        }
    }

    private void Park(ReceivedWebhook row, DateTimeOffset now, string reason)
    {
        if (row.Attempts >= _options.MaxParkAttempts)
        {
            Finish(row, WebhookStatus.Failed, now, $"Gave up after {row.Attempts} attempts: {reason}");
            return;
        }

        // 1, 2, 4, 8 ... minutes, capped.
        var delay = TimeSpan.FromTicks(Math.Min(
            _options.ParkMaxDelay.Ticks,
            _options.ParkBaseDelay.Ticks * (1L << Math.Min(row.Attempts - 1, 20))));

        row.Status = WebhookStatus.Parked;
        row.NextAttemptAt = now + delay;
        row.LastError = Trim(reason);
    }

    private static void Finish(ReceivedWebhook row, WebhookStatus status, DateTimeOffset now, string? note)
    {
        row.Status = status;
        row.ProcessedAt = now;
        row.NextAttemptAt = null;
        row.LastError = Trim(note);
    }

    private static string? Trim(string? text) => text is { Length: > 1024 } ? text[..1024] : text;
}
