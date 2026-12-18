namespace HookLedger.Data;

/// <summary>Bound from the "Ledger" section.</summary>
public sealed class LedgerOptions
{
    public const string SectionName = "Ledger";

    public string QueueName { get; set; } = "webhooks";

    /// <summary>A parked event is retried this many times before it is marked failed.</summary>
    public int MaxParkAttempts { get; set; } = 10;

    public TimeSpan ParkBaseDelay { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan ParkMaxDelay { get; set; } = TimeSpan.FromHours(1);

    /// <summary>A pending event older than this was probably never queued; the sweep picks it up.</summary>
    public TimeSpan PendingGrace { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>A queue message seen this many times is poison: the event is marked failed.</summary>
    public int MaxDequeueCount { get; set; } = 5;

    /// <summary>
    /// When an event is parked, queue a hidden message that shows up when it is due. In Azure the
    /// worker scales to zero, so this is what wakes it; the sweep is only a safety net.
    /// </summary>
    public bool RequeueParked { get; set; } = true;
}
