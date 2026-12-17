namespace HookLedger.Domain.Ledger;

public enum PaymentStatus
{
    Paid,
    PartiallyRefunded,
    Refunded,
    Disputed,
}

/// <summary>The ledger's current view of one payment.</summary>
public sealed record PaymentSnapshot(
    PaymentStatus Status,
    long AmountMinor,
    long RefundedMinor,
    string Currency,
    string? CustomerRef,
    DateTimeOffset LastEventAt);
