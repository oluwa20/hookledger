namespace HookLedger.Worker;

/// <summary>
/// Placeholder consumer. In block 3 it reads the Storage queue, applies events
/// in order per customer, retries with backoff and parks early arrivals.
/// </summary>
public sealed partial class LedgerWorker(ILogger<LedgerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger);

        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            LogHeartbeat(logger, DateTimeOffset.UtcNow);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "LedgerWorker started; queue processing arrives in block 3")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "LedgerWorker heartbeat at {At}")]
    private static partial void LogHeartbeat(ILogger logger, DateTimeOffset at);
}
