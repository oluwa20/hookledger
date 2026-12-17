using System.Collections.Concurrent;
using HookLedger.Data;

namespace HookLedger.IntegrationTests;

/// <summary>Stands in for the Storage queue in tests that don't run containers.</summary>
public sealed class RecordingNotifier : IWebhookNotifier
{
    public ConcurrentQueue<long> Ids { get; } = new();

    public Task EnqueueAsync(long webhookId, CancellationToken cancellationToken)
    {
        Ids.Enqueue(webhookId);
        return Task.CompletedTask;
    }
}
