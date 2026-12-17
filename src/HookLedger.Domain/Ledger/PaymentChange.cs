namespace HookLedger.Domain.Ledger;

public enum PaymentChangeKind
{
    Paid,
    Refunded,
    Disputed,
}

/// <summary>
/// What a webhook means for one payment. Refund amounts are the running total refunded so far,
/// which is what both providers send, so applying them in any order lands on the same result.
/// </summary>
public sealed record PaymentChange(
    PaymentChangeKind Kind,
    string PaymentRef,
    long AmountMinor,
    string Currency,
    string? CustomerRef,
    DateTimeOffset OccurredAt);
