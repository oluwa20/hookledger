using System.Diagnostics;
using Azure.Storage.Queues;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HookLedger.Data;

/// <summary>
/// One pass of the worker: read queued events and process them, then sweep for anything
/// that was never queued or is parked and due. The worker host just calls this in a loop.
/// </summary>
public sealed partial class WebhookQueueConsumer(
    QueueClient queue,
    IServiceScopeFactory scopes,
    IOptions<LedgerOptions> options,
    ILogger<WebhookQueueConsumer> logger)
{
    private readonly LedgerOptions _options = options.Value;

    public Task EnsureQueueAsync(CancellationToken cancellationToken) =>
        queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

    /// <summary>Returns how many queue messages were handled, so the host can back off when idle.</summary>
    public async Task<int> ReceiveOnceAsync(CancellationToken cancellationToken)
    {
        var messages = await queue.ReceiveMessagesAsync(
            maxMessages: 16,
            visibilityTimeout: TimeSpan.FromSeconds(60),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        foreach (var message in messages.Value)
        {
            if (!QueueMessage.TryParse(message.MessageText, out var id, out var parent))
            {
                LogBadMessage(logger, message.MessageId);
                await queue.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Continues the trace the intake request started, so one trace shows the whole path.
            using var activity = HookLedgerTelemetry.Source.StartActivity("process webhook", ActivityKind.Consumer, parent);
            activity?.SetTag("hookledger.webhook_id", id);
            activity?.SetTag("messaging.system", "azure_queue");
            activity?.SetTag("messaging.message.delivery_count", message.DequeueCount);

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<LedgerProcessor>();

                if (message.DequeueCount > _options.MaxDequeueCount)
                {
                    await processor.MarkFailedAsync(id, $"Queue message failed {message.DequeueCount - 1} times.", cancellationToken).ConfigureAwait(false);
                    LogPoison(logger, id);
                    HookLedgerTelemetry.EventsProcessed.Add(1, new KeyValuePair<string, object?>("outcome", "poison"));
                }
                else
                {
                    var outcome = await processor.ProcessAsync(id, cancellationToken).ConfigureAwait(false);
                    LogProcessed(logger, id, outcome);
                }

                await queue.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Leave the message: it becomes visible again and is retried, up to MaxDequeueCount.
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                LogRetry(logger, ex, id);
            }
        }

        return messages.Value.Length;
    }

    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<long> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            due = await scope.ServiceProvider.GetRequiredService<LedgerProcessor>()
                .FindDueAsync(50, cancellationToken).ConfigureAwait(false);
        }

        foreach (var id in due)
        {
            using var activity = HookLedgerTelemetry.Source.StartActivity("sweep webhook", ActivityKind.Internal);
            activity?.SetTag("hookledger.webhook_id", id);

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outcome = await scope.ServiceProvider.GetRequiredService<LedgerProcessor>()
                    .ProcessAsync(id, cancellationToken).ConfigureAwait(false);
                LogProcessed(logger, id, outcome);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRetry(logger, ex, id);
            }
        }

        return due.Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Event {WebhookId}: {Outcome}")]
    private static partial void LogProcessed(ILogger logger, long webhookId, ProcessOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event {WebhookId} failed this time; it will be retried")]
    private static partial void LogRetry(ILogger logger, Exception exception, long webhookId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Event {WebhookId} kept failing and was marked failed")]
    private static partial void LogPoison(ILogger logger, long webhookId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped unreadable queue message {MessageId}")]
    private static partial void LogBadMessage(ILogger logger, string messageId);
}
