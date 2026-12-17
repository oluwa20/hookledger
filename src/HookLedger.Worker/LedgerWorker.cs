using HookLedger.Data;

namespace HookLedger.Worker;

/// <summary>
/// Reads the queue and applies events to the ledger. Waits longer between empty polls,
/// which keeps Storage transactions (and cost) low when nothing is happening.
/// </summary>
public sealed partial class LedgerWorker(WebhookQueueConsumer consumer, TimeProvider clock, ILogger<LedgerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan MinIdleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxIdleDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await EnsureQueueAsync(stoppingToken);
        LogStarted(logger);

        var idleDelay = MinIdleDelay;
        var nextSweep = clock.GetUtcNow();

        while (!stoppingToken.IsCancellationRequested)
        {
            var handled = 0;
            try
            {
                handled = await consumer.ReceiveOnceAsync(stoppingToken);

                if (clock.GetUtcNow() >= nextSweep)
                {
                    handled += await consumer.SweepOnceAsync(stoppingToken);
                    nextSweep = clock.GetUtcNow() + SweepInterval;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogLoopError(logger, ex);
            }

            if (handled > 0)
            {
                idleDelay = MinIdleDelay;
                continue;
            }

            await Task.Delay(idleDelay, clock, stoppingToken);
            idleDelay = TimeSpan.FromTicks(Math.Min(idleDelay.Ticks * 2, MaxIdleDelay.Ticks));
        }
    }

    // Azurite or the Storage account may not be reachable the moment the container starts.
    private async Task EnsureQueueAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (true)
        {
            try
            {
                await consumer.EnsureQueueAsync(stoppingToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogQueueNotReady(logger, ex, delay);
                await Task.Delay(delay, clock, stoppingToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxIdleDelay.Ticks));
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "LedgerWorker started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "LedgerWorker loop failed; carrying on")]
    private static partial void LogLoopError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Queue not reachable yet; trying again in {Delay}")]
    private static partial void LogQueueNotReady(ILogger logger, Exception exception, TimeSpan delay);
}
