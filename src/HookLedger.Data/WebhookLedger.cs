using HookLedger.Domain;
using Microsoft.EntityFrameworkCore;

namespace HookLedger.Data;

public enum RecordOutcome
{
    Recorded,
    Duplicate,
}

/// <summary>Writes verified events to the ledger, once each.</summary>
public sealed class WebhookLedger(LedgerDbContext db)
{
    public async Task<RecordOutcome> RecordAsync(WebhookEvent evt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evt);

        if (await ExistsAsync(evt, cancellationToken).ConfigureAwait(false))
        {
            return RecordOutcome.Duplicate;
        }

        var row = ReceivedWebhook.From(evt);
        db.ReceivedWebhooks.Add(row);

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return RecordOutcome.Recorded;
        }
        catch (DbUpdateException)
        {
            // Another delivery of the same event won the race to insert.
            db.Entry(row).State = EntityState.Detached;
            if (await ExistsAsync(evt, cancellationToken).ConfigureAwait(false))
            {
                return RecordOutcome.Duplicate;
            }

            throw;
        }
    }

    private Task<bool> ExistsAsync(WebhookEvent evt, CancellationToken cancellationToken) =>
        db.ReceivedWebhooks.AnyAsync(
            w => w.Provider == evt.Provider && w.ProviderEventId == evt.ProviderEventId,
            cancellationToken);
}
