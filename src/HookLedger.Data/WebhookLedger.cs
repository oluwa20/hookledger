using HookLedger.Domain;
using Microsoft.EntityFrameworkCore;

namespace HookLedger.Data;

public enum RecordOutcome
{
    Recorded,
    Duplicate,
}

public sealed record RecordResult(RecordOutcome Outcome, long Id);

/// <summary>Writes verified events to the ledger, once each.</summary>
public sealed class WebhookLedger(LedgerDbContext db)
{
    public async Task<RecordResult> RecordAsync(WebhookEvent evt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evt);

        if (await FindIdAsync(evt, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return new RecordResult(RecordOutcome.Duplicate, existing);
        }

        var row = ReceivedWebhook.From(evt);
        db.ReceivedWebhooks.Add(row);

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new RecordResult(RecordOutcome.Recorded, row.Id);
        }
        catch (DbUpdateException)
        {
            // Another delivery of the same event won the race to insert.
            db.Entry(row).State = EntityState.Detached;
            if (await FindIdAsync(evt, cancellationToken).ConfigureAwait(false) is { } winner)
            {
                return new RecordResult(RecordOutcome.Duplicate, winner);
            }

            throw;
        }
    }

    private async Task<long?> FindIdAsync(WebhookEvent evt, CancellationToken cancellationToken) =>
        await db.ReceivedWebhooks
            .Where(w => w.Provider == evt.Provider && w.ProviderEventId == evt.ProviderEventId)
            .Select(w => (long?)w.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
}
