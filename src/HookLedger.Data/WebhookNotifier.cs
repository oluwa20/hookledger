using System.Globalization;
using Azure.Storage.Queues;

namespace HookLedger.Data;

/// <summary>Tells the worker an event is waiting. The message holds only the ledger row id.</summary>
public interface IWebhookNotifier
{
    Task EnqueueAsync(long webhookId, CancellationToken cancellationToken);
}

public sealed class StorageQueueNotifier(QueueClient queue) : IWebhookNotifier
{
    public async Task EnqueueAsync(long webhookId, CancellationToken cancellationToken) =>
        await queue.SendMessageAsync(webhookId.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
}
