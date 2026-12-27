using System.Net;
using System.Net.Http.Json;
using HookLedger.Api;
using HookLedger.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HookLedger.IntegrationTests;

/// <summary>The public demo page and its endpoints, on SQLite with the queue faked.</summary>
public class DemoTests(HookLedgerApiFactory factory) : IClassFixture<HookLedgerApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Sent(string PaymentRef, string EventType, string Result, int HttpStatus);

    private sealed record View(string PaymentRef, PaymentView? Payment, IReadOnlyList<EventView> Events);

    private sealed record PaymentView(string Status, long AmountMinor, long RefundedMinor);

    private sealed record EventView(string EventId, string Type, string Status, int Attempts);

    private async Task<Sent> StartAsync(string scenario)
    {
        var response = await _client.PostAsJsonAsync("/demo/payments", new { scenario }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Sent>(Ct))!;
    }

    private async Task<View> GetAsync(string paymentRef) =>
        (await _client.GetFromJsonAsync<View>($"/demo/payments/{paymentRef}", Ct))!;

    private async Task ProcessQueuedAsync()
    {
        foreach (var id in factory.Notifier.Ids.ToList())
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<LedgerProcessor>().ProcessAsync(id, Ct);
        }
    }

    [Fact]
    public async Task Home_page_is_the_demo_with_a_strict_content_policy()
    {
        var response = await _client.GetAsync(new Uri("/", UriKind.Relative), Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("HookLedger", html, StringComparison.Ordinal);
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("demo.css", "text/css")]
    [InlineData("demo.js", "text/javascript")]
    [InlineData("fonts/atkinson-next.woff2", "font/woff2")]
    public async Task Page_files_are_served_and_checked_for_changes(string path, string mediaType)
    {
        var response = await _client.GetAsync(new Uri($"/{path}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task A_charge_goes_through_the_real_intake_and_reaches_the_ledger()
    {
        var sent = await StartAsync("charge");

        Assert.Matches("^ch_demo_[0-9a-f]{16}$", sent.PaymentRef);
        Assert.Equal("accepted", sent.Result);
        Assert.Equal(202, sent.HttpStatus);

        await ProcessQueuedAsync();
        var view = await GetAsync(sent.PaymentRef);

        Assert.Equal("Paid", view.Payment!.Status);
        Assert.Equal(4200, view.Payment.AmountMinor);
        Assert.Equal("Applied", Assert.Single(view.Events).Status);
    }

    [Fact]
    public async Task Sending_the_same_event_again_is_a_duplicate_and_stored_once()
    {
        var sent = await StartAsync("charge");

        var again = await _client.PostAsync(new Uri($"/demo/payments/{sent.PaymentRef}/resend", UriKind.Relative), null, Ct);
        var result = await again.Content.ReadFromJsonAsync<Sent>(Ct);

        Assert.Equal("duplicate", result!.Result);
        Assert.Equal(200, result.HttpStatus);
        Assert.Single((await GetAsync(sent.PaymentRef)).Events);
    }

    [Fact]
    public async Task Refund_first_is_set_aside_then_applied_when_the_charge_arrives()
    {
        var sent = await StartAsync("refund-first");
        await ProcessQueuedAsync();

        var parked = await GetAsync(sent.PaymentRef);
        Assert.Null(parked.Payment);
        Assert.Equal("Parked", Assert.Single(parked.Events).Status);

        var charge = await _client.PostAsync(new Uri($"/demo/payments/{sent.PaymentRef}/charge", UriKind.Relative), null, Ct);
        Assert.Equal(HttpStatusCode.OK, charge.StatusCode);
        await ProcessQueuedAsync();

        var view = await GetAsync(sent.PaymentRef);
        Assert.Equal("Refunded", view.Payment!.Status);
        Assert.Equal(4200, view.Payment.RefundedMinor);
        Assert.All(view.Events, e => Assert.Equal("Applied", e.Status));
    }

    [Theory]
    [InlineData("ch_l1")]
    [InlineData("ch_demo_123")]
    [InlineData("ch_demo_0123456789abcdef")]
    public async Task Only_existing_demo_payments_can_be_read(string paymentRef)
    {
        // Real payments are never shown, malformed references are refused, and unknown ones are not found.
        var response = await _client.GetAsync(new Uri($"/demo/payments/{paymentRef}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_scenario_is_refused()
    {
        var response = await _client.PostAsJsonAsync("/demo/payments", new { scenario = "chargeback" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Responses_never_carry_the_signing_secret()
    {
        var sent = await StartAsync("charge");
        var body = await _client.GetStringAsync(new Uri($"/demo/payments/{sent.PaymentRef}", UriKind.Relative), Ct);

        Assert.DoesNotContain(HookLedgerApiFactory.StripeSecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain("Stripe-Signature", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Old_demo_rows_are_cleaned_up_and_real_rows_are_left_alone()
    {
        var sent = await StartAsync("charge");
        await ProcessQueuedAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
            var old = DateTimeOffset.UtcNow.AddHours(-2);
            foreach (var row in await db.ReceivedWebhooks.Where(w => w.ProviderEventId.StartsWith("evt_demo_")).ToListAsync(Ct))
            {
                row.ReceivedAt = old;
            }

            foreach (var payment in await db.Payments.Where(p => p.PaymentRef.StartsWith("ch_demo_")).ToListAsync(Ct))
            {
                payment.UpdatedAt = old;
            }

            db.ReceivedWebhooks.Add(new ReceivedWebhook
            {
                ProviderEventId = "evt_real_kept",
                EventType = "charge.succeeded",
                RawPayload = "{}",
                ReceivedAt = old,
                OccurredAt = old,
            });
            await db.SaveChangesAsync(Ct);
        }

        DemoEndpoints.ResetCleanupClock();
        await StartAsync("charge");

        var gone = await _client.GetAsync(new Uri($"/demo/payments/{sent.PaymentRef}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(1, await factory.CountAsync("evt_real_kept"));
    }

    [Fact]
    public async Task Too_many_sends_from_one_visitor_get_429()
    {
        await using var limited = factory.WithWebHostBuilder(b => b.UseSetting("Demo:WritesPerMinute", "2"));
        var client = limited.CreateClient();

        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 3; i++)
        {
            last = (await client.PostAsJsonAsync("/demo/payments", new { scenario = "charge" }, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task Demo_can_be_switched_off()
    {
        await using var off = factory.WithWebHostBuilder(b => b.UseSetting("Demo:Enabled", "false"));
        var response = await off.CreateClient().PostAsJsonAsync("/demo/payments", new { scenario = "charge" }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
