using HookLedger.Domain;
using HookLedger.Domain.Ledger;
using HookLedger.Domain.Parsing;
using static HookLedger.UnitTests.TestPayloads;

namespace HookLedger.UnitTests;

public class PaymentChangeReaderTests
{
    private static WebhookEvent Stripe(string json) => StripeEventParser.Parse(Utf8(json), Now);

    private static WebhookEvent Lemon(string json) => LemonSqueezyEventParser.Parse(Utf8(json), null, Now);

    [Fact]
    public void Stripe_charge_succeeded_is_a_payment()
    {
        var change = PaymentChangeReader.Read(Stripe("""
            {"id":"evt_1","type":"charge.succeeded","created":1797481800,
             "data":{"object":{"id":"ch_1","object":"charge","amount":2500,"currency":"usd","customer":"cus_42"}}}
            """))!;

        Assert.Equal(new PaymentChange(PaymentChangeKind.Paid, "ch_1", 2500, "USD", "cus_42", DateTimeOffset.FromUnixTimeSeconds(1797481800)), change);
    }

    [Fact]
    public void Stripe_charge_refunded_uses_the_running_refund_total()
    {
        var change = PaymentChangeReader.Read(Stripe("""
            {"id":"evt_2","type":"charge.refunded","created":1797481900,
             "data":{"object":{"id":"ch_1","object":"charge","amount":2500,"amount_refunded":1000,"currency":"usd"}}}
            """))!;

        Assert.Equal(PaymentChangeKind.Refunded, change.Kind);
        Assert.Equal(1000, change.AmountMinor);
    }

    [Fact]
    public void Stripe_dispute_points_at_its_charge()
    {
        var change = PaymentChangeReader.Read(Stripe("""
            {"id":"evt_3","type":"charge.dispute.created","created":1797482000,
             "data":{"object":{"id":"dp_1","object":"dispute","charge":"ch_1","amount":2500,"currency":"usd"}}}
            """))!;

        Assert.Equal(PaymentChangeKind.Disputed, change.Kind);
        Assert.Equal("ch_1", change.PaymentRef);
    }

    [Fact]
    public void Stripe_event_that_doesnt_move_money_is_skipped()
    {
        Assert.Null(PaymentChangeReader.Read(Stripe("""
            {"id":"evt_4","type":"customer.updated","created":1797482000,"data":{"object":{"id":"cus_42","object":"customer"}}}
            """)));
    }

    [Fact]
    public void Lemon_squeezy_order_and_refund_are_read()
    {
        var paid = PaymentChangeReader.Read(Lemon("""
            {"meta":{"event_name":"order_created"},"data":{"type":"orders","id":"77",
             "attributes":{"customer_id":7,"total":1999,"currency":"USD","updated_at":"2026-12-17T04:29:05Z"}}}
            """))!;
        var refunded = PaymentChangeReader.Read(Lemon("""
            {"meta":{"event_name":"order_refunded"},"data":{"type":"orders","id":"77",
             "attributes":{"customer_id":7,"total":1999,"refunded_amount":500,"currency":"USD","updated_at":"2026-12-17T05:00:00Z"}}}
            """))!;

        Assert.Equal((PaymentChangeKind.Paid, "77", 1999L), (paid.Kind, paid.PaymentRef, paid.AmountMinor));
        Assert.Equal((PaymentChangeKind.Refunded, "77", 500L), (refunded.Kind, refunded.PaymentRef, refunded.AmountMinor));
    }

    [Fact]
    public void Payment_event_missing_its_amount_throws()
    {
        var evt = Stripe("""{"id":"evt_5","type":"charge.succeeded","created":1797481800,"data":{"object":{"id":"ch_9","currency":"usd"}}}""");

        Assert.Throws<WebhookPayloadException>(() => PaymentChangeReader.Read(evt));
    }
}
