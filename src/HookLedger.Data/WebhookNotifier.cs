using System.Diagnostics;
using Azure.Storage.Queues;

namespace HookLedger.Data;

/// <summary>Tells the worker an event is waiting. The message holds the ledger row id and the current trace id.</summary>
public interface IWebhookNotifier
{
    Task EnqueueAsync(long webhookId, CancellationToken cancellationToken);

    /// <summary>
    /// Queues a message that stays hidden for <paramref name="delay"/>. Used to wake the worker for a
    /// parked event, so the worker can scale to zero between deliveries and still retry on time.
    /// </summary>
    Task EnqueueAsync(long webhookId, TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class StorageQueueNotifier(QueueClient queue) : IWebhookNotifier
{
    // Storage queues hide a message for at most 7 days.
    private static readonly TimeSpan MaxDelay = TimeSpan.FromDays(7);

    public Task EnqueueAsync(long webhookId, CancellationToken cancellationToken) =>
        EnqueueAsync(webhookId, TimeSpan.Zero, cancellationToken);

    public async Task EnqueueAsync(long webhookId, TimeSpan delay, CancellationToken cancellationToken)
    {
        var hidden = delay <= TimeSpan.Zero ? (TimeSpan?)null : (delay > MaxDelay ? MaxDelay : delay);
        await queue.SendMessageAsync(
            QueueMessage.Format(webhookId, Activity.Current?.Id),
            visibilityTimeout: hidden,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
