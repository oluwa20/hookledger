using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using HookLedger.Data;
using HookLedger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HookLedger.IntegrationTests;

public class WebhookIntakeTests(HookLedgerApiFactory factory) : IClassFixture<HookLedgerApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string StripeEvent(string id) =>
        """{"id":"__ID__","object":"event","type":"charge.succeeded","created":1797481800,"data":{"object":{"id":"ch_1","object":"charge","customer":"cus_42"}}}"""
            .Replace("__ID__", id, StringComparison.Ordinal);

    private static string LemonSqueezyEvent(string orderId) =>
        """{"meta":{"event_name":"order_created"},"data":{"type":"orders","id":"__ID__","attributes":{"customer_id":7,"updated_at":"2026-12-17T04:29:05.000000Z"}}}"""
            .Replace("__ID__", orderId, StringComparison.Ordinal);

    [Fact]
    public async Task Valid_stripe_event_is_accepted_once_and_retries_are_duplicates()
    {
        var body = StripeEvent("evt_dupe_1");

        using var first = Signing.Stripe(body);
        var accepted = await _client.SendAsync(first, Ct);

        using var retry = Signing.Stripe(body);
        var duplicate = await _client.SendAsync(retry, Ct);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal("duplicate", (await duplicate.Content.ReadFromJsonAsync<IntakeResponse>(Ct))!.Status);
        Assert.Equal(1, await factory.CountAsync("evt_dupe_1"));
    }

    [Fact]
    public async Task Forged_stripe_event_is_rejected_and_not_stored()
    {
        using var request = Signing.Stripe(StripeEvent("evt_forged"), secret: "attacker-secret");
        var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await factory.CountAsync("evt_forged"));
    }

    [Fact]
    public async Task Replayed_stripe_signature_older_than_five_minutes_is_rejected()
    {
        using var request = Signing.Stripe(StripeEvent("evt_replayed"), signedAt: DateTimeOffset.UtcNow.AddMinutes(-10));
        var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await factory.CountAsync("evt_replayed"));
    }

    [Fact]
    public async Task Unsigned_request_is_rejected()
    {
        using var request = Signing.Post("/webhooks/stripe", StripeEvent("evt_unsigned"));
        var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Signed_but_unreadable_body_returns_400()
    {
        using var request = Signing.Stripe("""{"type":"charge.succeeded"}""");
        var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Valid_lemon_squeezy_event_is_accepted_once()
    {
        var body = LemonSqueezyEvent("501");

        using var first = Signing.LemonSqueezy(body);
        var accepted = await _client.SendAsync(first, Ct);

        using var retry = Signing.LemonSqueezy(body);
        var duplicate = await _client.SendAsync(retry, Ct);

        var key = (await accepted.Content.ReadFromJsonAsync<IntakeResponse>(Ct))!.Key;
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.StartsWith("lemonsqueezy:order_created:orders:501:", key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forged_lemon_squeezy_event_is_rejected()
    {
        using var request = Signing.LemonSqueezy(LemonSqueezyEvent("502"), secret: "attacker-secret");
        var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Database_refuses_a_second_row_for_the_same_event()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
        var at = DateTimeOffset.Parse("2026-12-17T04:30:00Z", CultureInfo.InvariantCulture);

        ReceivedWebhook Row() => new()
        {
            Provider = PaymentProvider.Stripe,
            ProviderEventId = "evt_race",
            EventType = "charge.succeeded",
            OccurredAt = at,
            ReceivedAt = at,
            RawPayload = "{}",
        };

        db.ReceivedWebhooks.Add(Row());
        await db.SaveChangesAsync(Ct);

        db.ReceivedWebhooks.Add(Row());
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    private sealed record IntakeResponse(string Status, string Key);
}
