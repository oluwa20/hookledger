using HookLedger.Domain;
using HookLedger.Domain.Parsing;
using static HookLedger.UnitTests.TestPayloads;

namespace HookLedger.UnitTests;

public class EventParserTests
{
    [Fact]
    public void Stripe_event_is_read()
    {
        var evt = StripeEventParser.Parse(Utf8(StripeChargeSucceeded), Now);

        Assert.Equal(PaymentProvider.Stripe, evt.Provider);
        Assert.Equal("evt_1Abc", evt.ProviderEventId);
        Assert.Equal("charge.succeeded", evt.EventType);
        Assert.Equal("cus_42", evt.CustomerRef);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797481800), evt.OccurredAt);
        Assert.Equal(StripeChargeSucceeded, evt.RawPayload);
    }

    [Fact]
    public void Stripe_customer_event_uses_its_own_id()
    {
        var body = """{"id":"evt_2","type":"customer.created","created":1797481800,"data":{"object":{"id":"cus_9","object":"customer"}}}""";

        Assert.Equal("cus_9", StripeEventParser.Parse(Utf8(body), Now).CustomerRef);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"type":"charge.succeeded"}""")]
    [InlineData("""{"id":"evt_3"}""")]
    public void Unreadable_stripe_event_throws(string body)
    {
        Assert.Throws<WebhookPayloadException>(() => StripeEventParser.Parse(Utf8(body), Now));
    }

    [Fact]
    public void Lemon_squeezy_event_is_read()
    {
        var evt = LemonSqueezyEventParser.Parse(Utf8(LemonSqueezyOrderCreated), "order_created", Now);

        Assert.Equal(PaymentProvider.LemonSqueezy, evt.Provider);
        Assert.Equal("order_created", evt.EventType);
        Assert.Equal("7", evt.CustomerRef);
        Assert.StartsWith("order_created:orders:1:", evt.ProviderEventId, StringComparison.Ordinal);
    }

    [Fact]
    public void Lemon_squeezy_retry_gets_the_same_event_id()
    {
        var first = LemonSqueezyEventParser.Parse(Utf8(LemonSqueezyOrderCreated), null, Now);
        var retry = LemonSqueezyEventParser.Parse(Utf8(LemonSqueezyOrderCreated), null, Now.AddMinutes(10));

        Assert.Equal(first.IdempotencyKey, retry.IdempotencyKey);
    }

    [Fact]
    public void Lemon_squeezy_later_change_gets_a_new_event_id()
    {
        var later = LemonSqueezyOrderCreated
            .Replace("order_created", "order_refunded", StringComparison.Ordinal)
            .Replace("04:29:05", "05:10:00", StringComparison.Ordinal);

        var first = LemonSqueezyEventParser.Parse(Utf8(LemonSqueezyOrderCreated), null, Now);
        var refund = LemonSqueezyEventParser.Parse(Utf8(later), null, Now);

        Assert.NotEqual(first.ProviderEventId, refund.ProviderEventId);
    }

    [Theory]
    [InlineData("""{"data":{"type":"orders","id":"1","attributes":{"updated_at":"2026-12-17T04:29:05Z"}}}""")]
    [InlineData("""{"meta":{"event_name":"order_created"},"data":{"type":"orders","id":"1","attributes":{}}}""")]
    [InlineData("""{"meta":{"event_name":"order_created"}}""")]
    public void Unreadable_lemon_squeezy_event_throws(string body)
    {
        Assert.Throws<WebhookPayloadException>(() => LemonSqueezyEventParser.Parse(Utf8(body), null, Now));
    }
}
