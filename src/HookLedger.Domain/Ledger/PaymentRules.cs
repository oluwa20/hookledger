namespace HookLedger.Domain.Ledger;

public enum DecisionKind
{
    /// <summary>Write <see cref="Decision.Next"/> to the ledger.</summary>
    Apply,

    /// <summary>The payment this event depends on hasn't arrived yet. Keep the event and try again later.</summary>
    Park,

    /// <summary>The event changes nothing, for example a second "paid" for a payment already recorded.</summary>
    Ignore,
}

public sealed record Decision(DecisionKind Kind, PaymentSnapshot? Next, string Reason)
{
    public static Decision Apply(PaymentSnapshot next, string reason) => new(DecisionKind.Apply, next, reason);

    public static Decision Park(string reason) => new(DecisionKind.Park, null, reason);

    public static Decision Ignore(string reason) => new(DecisionKind.Ignore, null, reason);
}

/// <summary>
/// The ordering rules. Providers don't promise order, so every rule gives the same final state
/// whichever order the events arrive in, and parks events that need a payment we haven't seen.
/// </summary>
public static class PaymentRules
{
    public static Decision Decide(PaymentSnapshot? current, PaymentChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return change.Kind switch
        {
            PaymentChangeKind.Paid => Paid(current, change),
            PaymentChangeKind.Refunded => Refunded(current, change),
            PaymentChangeKind.Disputed => Disputed(current, change),
            _ => Decision.Ignore($"Unhandled change '{change.Kind}'."),
        };
    }

    private static Decision Paid(PaymentSnapshot? current, PaymentChange change) =>
        current is null
            ? Decision.Apply(
                new PaymentSnapshot(PaymentStatus.Paid, change.AmountMinor, 0, change.Currency, change.CustomerRef, change.OccurredAt),
                "Payment recorded.")
            : Decision.Ignore("Payment already recorded.");

    private static Decision Refunded(PaymentSnapshot? current, PaymentChange change)
    {
        if (current is null)
        {
            return Decision.Park("Refund arrived before its payment.");
        }

        // Refund events carry the total refunded so far, so the larger figure is always the newer truth.
        var refunded = Math.Max(current.RefundedMinor, change.AmountMinor);
        if (refunded == current.RefundedMinor)
        {
            return Decision.Ignore("Refund already reflected.");
        }

        var status = current.Status == PaymentStatus.Disputed
            ? PaymentStatus.Disputed
            : refunded >= current.AmountMinor ? PaymentStatus.Refunded : PaymentStatus.PartiallyRefunded;

        return Decision.Apply(
            current with { Status = status, RefundedMinor = refunded, LastEventAt = Later(current.LastEventAt, change.OccurredAt) },
            "Refund recorded.");
    }

    private static Decision Disputed(PaymentSnapshot? current, PaymentChange change)
    {
        if (current is null)
        {
            return Decision.Park("Dispute arrived before its payment.");
        }

        return current.Status == PaymentStatus.Disputed
            ? Decision.Ignore("Dispute already recorded.")
            : Decision.Apply(
                current with { Status = PaymentStatus.Disputed, LastEventAt = Later(current.LastEventAt, change.OccurredAt) },
                "Dispute recorded.");
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
