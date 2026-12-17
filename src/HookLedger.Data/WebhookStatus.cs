namespace HookLedger.Data;

public enum WebhookStatus
{
    /// <summary>Stored, waiting for the worker.</summary>
    Pending,

    /// <summary>Applied to the payment ledger.</summary>
    Applied,

    /// <summary>Kept as received, but it doesn't move money (or changes nothing).</summary>
    Ignored,

    /// <summary>Arrived before the payment it depends on. Retried with backoff.</summary>
    Parked,

    /// <summary>Gave up. Needs a look, then a replay.</summary>
    Failed,
}
