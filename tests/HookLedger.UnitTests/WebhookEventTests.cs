using HookLedger.Domain;

namespace HookLedger.UnitTests;

public class WebhookEventTests
{
    [Theory]
    [InlineData(PaymentProvider.Stripe, "evt_123", "stripe:evt_123")]
    [InlineData(PaymentProvider.LemonSqueezy, "42", "lemonsqueezy:42")]
    public void IdempotencyKey_combines_provider_and_event_id(PaymentProvider provider, string eventId, string expected)
    {
        var evt = Sample(provider, eventId);

        Assert.Equal(expected, evt.IdempotencyKey);
    }

    [Fact]
    public void Same_event_delivered_twice_has_the_same_key()
    {
        var first = Sample(PaymentProvider.Stripe, "evt_dup");
        var retry = first with { ReceivedAt = first.ReceivedAt.AddMinutes(5) };

        Assert.Equal(first.IdempotencyKey, retry.IdempotencyKey);
    }

    private static WebhookEvent Sample(PaymentProvider provider, string eventId) =>
        new(provider, eventId, "charge.succeeded", "cus_1",
            DateTimeOffset.Parse("2026-12-17T04:30:00Z", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse("2026-12-17T04:30:01Z", System.Globalization.CultureInfo.InvariantCulture),
            "{}");
}
