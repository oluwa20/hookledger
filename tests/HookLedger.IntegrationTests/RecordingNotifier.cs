using System.Collections.Concurrent;
using HookLedger.Data;

namespace HookLedger.IntegrationTests;

/// <summary>Stands in for the Storage queue in tests that don't run containers.</summary>
public sealed class RecordingNotifier : IWebhookNotifier
{
    public ConcurrentQueue<long> Ids { get; } = new();

    /// <summary>Hidden wake-up messages for parked events, with how long each stays hidden.</summary>
    public ConcurrentQueue<(long Id, TimeSpan Delay)> Delayed { get; } = new();

    public Task EnqueueAsync(long webhookId, CancellationToken cancellationToken)
    {
        Ids.Enqueue(webhookId);
        return Task.CompletedTask;
    }

    public Task EnqueueAsync(long webhookId, TimeSpan delay, CancellationToken cancellationToken)
    {
        Delayed.Enqueue((webhookId, delay));
        return Task.CompletedTask;
    }
}
