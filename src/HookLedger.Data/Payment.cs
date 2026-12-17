using HookLedger.Domain;
using HookLedger.Domain.Ledger;

namespace HookLedger.Data;

/// <summary>One row per payment, kept up to date by the worker.</summary>
public class Payment
{
    public long Id { get; set; }

    public PaymentProvider Provider { get; set; }

    public required string PaymentRef { get; set; }

    public PaymentStatus Status { get; set; }

    public long AmountMinor { get; set; }

    public long RefundedMinor { get; set; }

    public required string Currency { get; set; }

    public string? CustomerRef { get; set; }

    public DateTimeOffset LastEventAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Two workers updating the same payment at once: the second save fails and its message is retried.</summary>
    public Guid Version { get; set; }

    public PaymentSnapshot ToSnapshot() =>
        new(Status, AmountMinor, RefundedMinor, Currency, CustomerRef, LastEventAt);

    public void Apply(PaymentSnapshot next, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(next);

        Status = next.Status;
        AmountMinor = next.AmountMinor;
        RefundedMinor = next.RefundedMinor;
        Currency = next.Currency;
        CustomerRef = next.CustomerRef;
        LastEventAt = next.LastEventAt;
        UpdatedAt = now;
        Version = Guid.NewGuid();
    }
}
