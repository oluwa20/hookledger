using System.Net;
using System.Net.Http.Json;
using HookLedger.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HookLedger.IntegrationTests;

/// <summary>Intake hand-off, processing and the admin endpoints, on SQLite with the queue faked.</summary>
public class ProcessingTests(HookLedgerApiFactory factory) : IClassFixture<HookLedgerApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Charge(string eventId, string type, string chargeId, long refunded = 0) =>
        """{"id":"__E__","object":"event","type":"__T__","created":1797481800,"data":{"object":{"id":"__C__","object":"charge","amount":2500,"amount_refunded":__R__,"currency":"usd","customer":"cus_42"}}}"""
            .Replace("__E__", eventId, StringComparison.Ordinal)
            .Replace("__T__", type, StringComparison.Ordinal)
            .Replace("__C__", chargeId, StringComparison.Ordinal)
            .Replace("__R__", refunded.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private async Task<long> PostAsync(string body)
    {
        using var request = Signing.Stripe(body);
        var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return factory.Notifier.Ids.Last();
    }

    private async Task<ProcessOutcome> ProcessAsync(long id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LedgerProcessor>().ProcessAsync(id, Ct);
    }

    private async Task<T> QueryAsync<T>(Func<LedgerDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<LedgerDbContext>());
    }

    [Fact]
    public async Task Accepted_event_is_handed_to_the_queue()
    {
        var before = factory.Notifier.Ids.Count;

        await PostAsync(Charge("evt_q1", "charge.succeeded", "ch_q1"));

        Assert.Equal(before + 1, factory.Notifier.Ids.Count);
    }

    [Fact]
    public async Task Refund_before_its_charge_is_parked_then_applied_when_the_charge_arrives()
    {
        var refund = await PostAsync(Charge("evt_o2", "charge.refunded", "ch_o1", refunded: 2500));
        var charge = await PostAsync(Charge("evt_o1", "charge.succeeded", "ch_o1"));

        Assert.Equal(ProcessOutcome.Parked, await ProcessAsync(refund));
        Assert.Equal(ProcessOutcome.Applied, await ProcessAsync(charge));

        var payment = await QueryAsync(db => db.Payments.SingleAsync(p => p.PaymentRef == "ch_o1", Ct));
        var refundRow = await QueryAsync(db => db.ReceivedWebhooks.SingleAsync(w => w.Id == refund, Ct));

        Assert.Equal(HookLedger.Domain.Ledger.PaymentStatus.Refunded, payment.Status);
        Assert.Equal(2500, payment.RefundedMinor);
        Assert.Equal(WebhookStatus.Applied, refundRow.Status);
    }

    [Fact]
    public async Task Parked_event_queues_a_hidden_wake_up_for_when_it_is_due()
    {
        var refund = await PostAsync(Charge("evt_w2", "charge.refunded", "ch_w1", refunded: 500));

        Assert.Equal(ProcessOutcome.Parked, await ProcessAsync(refund));

        var wake = Assert.Single(factory.Notifier.Delayed, d => d.Id == refund);
        Assert.InRange(wake.Delay, TimeSpan.FromSeconds(55), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Early_wake_up_leaves_a_parked_event_alone()
    {
        var refund = await PostAsync(Charge("evt_e2", "charge.refunded", "ch_e1", refunded: 500));
        Assert.Equal(ProcessOutcome.Parked, await ProcessAsync(refund));

        Assert.Equal(ProcessOutcome.NotDue, await ProcessAsync(refund));

        var row = await QueryAsync(db => db.ReceivedWebhooks.SingleAsync(w => w.Id == refund, Ct));
        Assert.Equal(WebhookStatus.Parked, row.Status);
        Assert.Equal(1, row.Attempts);
    }

    [Fact]
    public async Task Processing_the_same_event_twice_does_nothing_the_second_time()
    {
        var id = await PostAsync(Charge("evt_t1", "charge.succeeded", "ch_t1"));

        Assert.Equal(ProcessOutcome.Applied, await ProcessAsync(id));
        Assert.Equal(ProcessOutcome.AlreadyDone, await ProcessAsync(id));
    }

    [Fact]
    public async Task Admin_endpoints_need_the_key()
    {
        var response = await _client.GetAsync(new Uri("/admin/events", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Failed_event_can_be_replayed()
    {
        var id = await PostAsync(Charge("evt_r1", "charge.succeeded", "ch_r1"));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LedgerProcessor>().MarkFailedAsync(id, "Simulated outage.", Ct);
        }

        using var replay = new HttpRequestMessage(HttpMethod.Post, new Uri($"/admin/events/{id}/replay", UriKind.Relative));
        replay.Headers.Add("X-Admin-Key", HookLedgerApiFactory.AdminKey);
        var replayed = await _client.SendAsync(replay, Ct);

        Assert.Equal(HttpStatusCode.Accepted, replayed.StatusCode);
        Assert.Equal(id, factory.Notifier.Ids.Last());
        Assert.Equal(ProcessOutcome.Applied, await ProcessAsync(id));
    }

    [Fact]
    public async Task Payment_lookup_shows_status_and_events()
    {
        var id = await PostAsync(Charge("evt_l1", "charge.succeeded", "ch_l1"));
        await ProcessAsync(id);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/admin/payments/stripe/ch_l1", UriKind.Relative));
        request.Headers.Add("X-Admin-Key", HookLedgerApiFactory.AdminKey);
        var response = await _client.SendAsync(request, Ct);
        var body = await response.Content.ReadFromJsonAsync<PaymentView>(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Paid", body!.Status);
        Assert.Single(body.Events);
    }

    private sealed record PaymentView(string Status, long? AmountMinor, IReadOnlyList<object> Events);
}
