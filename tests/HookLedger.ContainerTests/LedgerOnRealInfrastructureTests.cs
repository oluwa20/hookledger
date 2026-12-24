using System.Net;
using HookLedger.Data;
using HookLedger.Domain.Ledger;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HookLedger.ContainerTests;

public class LedgerOnRealInfrastructureTests(ContainersFixture fixture) : IClassFixture<ContainersFixture>
{
    private readonly HttpClient _client = fixture.Api.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpStatusCode> PostAsync(string body)
    {
        using var request = Stripe.Signed(body);
        return (await _client.SendAsync(request, Ct)).StatusCode;
    }

    [Fact]
    public async Task Migrations_build_the_schema_on_postgresql()
    {
        var applied = await fixture.QueryAsync(db => db.Database.GetAppliedMigrationsAsync(Ct));
        var pending = await fixture.QueryAsync(db => db.Database.GetPendingMigrationsAsync(Ct));

        Assert.Contains(applied, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Empty(pending);
    }

    [Fact]
    public async Task Ten_simultaneous_deliveries_of_one_event_store_one_row()
    {
        var body = Stripe.Charge("evt_race_pg", "charge.succeeded", "ch_race");

        var statuses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => PostAsync(body)));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Accepted));
        Assert.Equal(9, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(1, await fixture.QueryAsync(db => db.ReceivedWebhooks.CountAsync(w => w.ProviderEventId == "evt_race_pg", Ct)));
    }

    [Fact]
    public async Task Refund_that_arrives_before_its_charge_ends_up_applied_through_the_queue()
    {
        Assert.Equal(HttpStatusCode.Accepted, await PostAsync(Stripe.Charge("evt_ooo_2", "charge.refunded", "ch_ooo", refunded: 2500)));
        await fixture.DrainQueueAsync(Ct);

        var parked = await fixture.QueryAsync(db => db.ReceivedWebhooks.SingleAsync(w => w.ProviderEventId == "evt_ooo_2", Ct));
        Assert.Equal(WebhookStatus.Parked, parked.Status);

        Assert.Equal(HttpStatusCode.Accepted, await PostAsync(Stripe.Charge("evt_ooo_1", "charge.succeeded", "ch_ooo")));
        await fixture.DrainQueueAsync(Ct);

        var payment = await fixture.QueryAsync(db => db.Payments.SingleAsync(p => p.PaymentRef == "ch_ooo", Ct));
        var statuses = await fixture.QueryAsync(db => db.ReceivedWebhooks
            .Where(w => w.PaymentRef == "ch_ooo").Select(w => w.Status).ToListAsync(Ct));

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
        Assert.All(statuses, s => Assert.Equal(WebhookStatus.Applied, s));
    }

    [Fact]
    public async Task Partial_refunds_in_reverse_order_keep_the_larger_total()
    {
        await PostAsync(Stripe.Charge("evt_pr_1", "charge.succeeded", "ch_pr"));
        await PostAsync(Stripe.Charge("evt_pr_3", "charge.refunded", "ch_pr", refunded: 1500));
        await PostAsync(Stripe.Charge("evt_pr_2", "charge.refunded", "ch_pr", refunded: 1000));
        await fixture.DrainQueueAsync(Ct);

        var payment = await fixture.QueryAsync(db => db.Payments.SingleAsync(p => p.PaymentRef == "ch_pr", Ct));

        Assert.Equal(PaymentStatus.PartiallyRefunded, payment.Status);
        Assert.Equal(1500, payment.RefundedMinor);
    }

    [Fact]
    public async Task Event_that_was_never_queued_is_found_by_the_sweep()
    {
        // Store an event directly, as if the queue had been down when it arrived.
        long id;
        await using (var scope = fixture.Api.Services.CreateAsyncScope())
        {
            var ledger = scope.ServiceProvider.GetRequiredService<WebhookLedger>();
            var evt = HookLedger.Domain.Parsing.StripeEventParser.Parse(
                System.Text.Encoding.UTF8.GetBytes(Stripe.Charge("evt_sweep", "charge.succeeded", "ch_sweep")),
                DateTimeOffset.UtcNow.AddMinutes(-5));
            id = (await ledger.RecordAsync(evt, Ct)).Id;
        }

        await fixture.Api.Services.GetRequiredService<WebhookQueueConsumer>().SweepOnceAsync(Ct);

        var row = await fixture.QueryAsync(db => db.ReceivedWebhooks.SingleAsync(w => w.Id == id, Ct));
        Assert.Equal(WebhookStatus.Applied, row.Status);
    }
}
