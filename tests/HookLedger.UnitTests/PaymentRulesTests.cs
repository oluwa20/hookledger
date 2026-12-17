using HookLedger.Domain.Ledger;
using static HookLedger.UnitTests.TestPayloads;

namespace HookLedger.UnitTests;

public class PaymentRulesTests
{
    private static PaymentChange Change(PaymentChangeKind kind, long amount, int minute = 0) =>
        new(kind, "ch_1", amount, "USD", "cus_42", Now.AddMinutes(minute));

    private static PaymentSnapshot Paid(long amount = 2500, long refunded = 0, PaymentStatus status = PaymentStatus.Paid) =>
        new(status, amount, refunded, "USD", "cus_42", Now);

    [Fact]
    public void First_payment_is_recorded()
    {
        var decision = PaymentRules.Decide(null, Change(PaymentChangeKind.Paid, 2500));

        Assert.Equal(DecisionKind.Apply, decision.Kind);
        Assert.Equal(PaymentStatus.Paid, decision.Next!.Status);
        Assert.Equal(2500, decision.Next.AmountMinor);
    }

    [Fact]
    public void Second_paid_event_for_the_same_payment_changes_nothing()
    {
        Assert.Equal(DecisionKind.Ignore, PaymentRules.Decide(Paid(), Change(PaymentChangeKind.Paid, 2500)).Kind);
    }

    [Fact]
    public void Refund_before_its_payment_is_parked()
    {
        Assert.Equal(DecisionKind.Park, PaymentRules.Decide(null, Change(PaymentChangeKind.Refunded, 2500)).Kind);
    }

    [Fact]
    public void Dispute_before_its_payment_is_parked()
    {
        Assert.Equal(DecisionKind.Park, PaymentRules.Decide(null, Change(PaymentChangeKind.Disputed, 2500)).Kind);
    }

    [Theory]
    [InlineData(1000, PaymentStatus.PartiallyRefunded)]
    [InlineData(2500, PaymentStatus.Refunded)]
    public void Refund_sets_the_status_from_the_amount(long refunded, PaymentStatus expected)
    {
        var decision = PaymentRules.Decide(Paid(), Change(PaymentChangeKind.Refunded, refunded));

        Assert.Equal(expected, decision.Next!.Status);
        Assert.Equal(refunded, decision.Next.RefundedMinor);
    }

    [Fact]
    public void Older_partial_refund_arriving_late_doesnt_lower_the_total()
    {
        // Two partial refunds: 1000 then 1500 in total. The 1500 event arrives first.
        var afterSecond = PaymentRules.Decide(Paid(), Change(PaymentChangeKind.Refunded, 1500, minute: 2)).Next!;

        var late = PaymentRules.Decide(afterSecond, Change(PaymentChangeKind.Refunded, 1000, minute: 1));

        Assert.Equal(DecisionKind.Ignore, late.Kind);
        Assert.Equal(1500, afterSecond.RefundedMinor);
    }

    [Fact]
    public void Same_events_in_any_order_reach_the_same_state()
    {
        PaymentChange[] events =
        [
            Change(PaymentChangeKind.Paid, 2500, 0),
            Change(PaymentChangeKind.Refunded, 1000, 1),
            Change(PaymentChangeKind.Refunded, 2500, 2),
        ];

        var inOrder = Replay(events);
        var reversed = Replay(events.Reverse());

        Assert.Equal(inOrder, reversed);
        Assert.Equal(PaymentStatus.Refunded, inOrder!.Status);
    }

    [Fact]
    public void Dispute_stays_disputed_when_a_refund_follows()
    {
        var disputed = Paid(status: PaymentStatus.Disputed);

        var decision = PaymentRules.Decide(disputed, Change(PaymentChangeKind.Refunded, 2500));

        Assert.Equal(PaymentStatus.Disputed, decision.Next!.Status);
        Assert.Equal(2500, decision.Next.RefundedMinor);
    }

    // Applies events like the worker does: parked ones are retried after each applied event.
    private static PaymentSnapshot? Replay(IEnumerable<PaymentChange> events)
    {
        PaymentSnapshot? state = null;
        var parked = new List<PaymentChange>();

        foreach (var change in events)
        {
            var decision = PaymentRules.Decide(state, change);
            if (decision.Kind == DecisionKind.Park)
            {
                parked.Add(change);
                continue;
            }

            if (decision.Kind == DecisionKind.Apply)
            {
                state = decision.Next;
                foreach (var waiting in parked.ToList())
                {
                    var retry = PaymentRules.Decide(state, waiting);
                    if (retry.Kind != DecisionKind.Park)
                    {
                        parked.Remove(waiting);
                        state = retry.Next ?? state;
                    }
                }
            }
        }

        return state;
    }
}
