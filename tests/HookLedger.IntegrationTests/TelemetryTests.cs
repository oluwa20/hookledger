using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using HookLedger.Data;
using Microsoft.Extensions.DependencyInjection;

namespace HookLedger.IntegrationTests;

public class TelemetryTests(HookLedgerApiFactory factory) : IClassFixture<HookLedgerApiFactory>
{
    [Fact]
    public void Queue_message_carries_the_trace_to_the_worker()
    {
        var traceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

        var text = QueueMessage.Format(42, traceParent);

        Assert.True(QueueMessage.TryParse(text, out var id, out var parent));
        Assert.Equal(42, id);
        Assert.Equal("0af7651916cd43dd8448eb211c80319c", parent.TraceId.ToHexString());
        Assert.Equal("b7ad6b7169203331", parent.SpanId.ToHexString());
    }

    [Fact]
    public void Bare_id_from_older_messages_is_still_read()
    {
        Assert.True(QueueMessage.TryParse("42", out var id, out var parent));
        Assert.Equal(42, id);
        Assert.Equal(default, parent);
    }

    [Fact]
    public void Bad_trace_part_keeps_the_id()
    {
        Assert.True(QueueMessage.TryParse("42|not-a-traceparent", out var id, out var parent));
        Assert.Equal(42, id);
        Assert.Equal(default, parent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("|00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01")]
    public void Unreadable_message_is_rejected(string text) =>
        Assert.False(QueueMessage.TryParse(text, out _, out _));

    [Fact]
    public void Message_without_a_trace_is_just_the_id() =>
        Assert.Equal("42", QueueMessage.Format(42, null));

    [Fact]
    public async Task Intake_counts_accepted_and_duplicate_webhooks()
    {
        var results = new ConcurrentBag<(string Provider, string Result)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == HookLedgerTelemetry.Name && instrument.Name == "hookledger.webhooks.received")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string? provider = null, result = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "provider") provider = tag.Value as string;
                if (tag.Key == "result") result = tag.Value as string;
            }

            results.Add((provider ?? "", result ?? ""));
        });
        listener.Start();

        using var client = factory.CreateClient();
        var body = """{"id":"evt_metrics_1","object":"event","type":"charge.succeeded","created":1797481800,"data":{"object":{"id":"ch_metrics_1","object":"charge","customer":"cus_m"}}}""";
        using var first = Signing.Stripe(body);
        using var retry = Signing.Stripe(body);

        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(first, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(retry, TestContext.Current.CancellationToken)).StatusCode);

        Assert.Contains(("Stripe", "accepted"), results);
        Assert.Contains(("Stripe", "duplicate"), results);
    }

    [Fact]
    public async Task Processing_runs_inside_an_apply_to_ledger_span()
    {
        var spans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == HookLedgerTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(listener);

        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<LedgerProcessor>();

        var outcome = await processor.ProcessAsync(long.MaxValue, TestContext.Current.CancellationToken);

        Assert.Equal(ProcessOutcome.NotFound, outcome);
        var span = Assert.Single(spans, s => s.OperationName == "apply to ledger" && Equals(s.GetTagItem("hookledger.webhook_id"), long.MaxValue));
        Assert.Equal("notfound", span.GetTagItem("hookledger.outcome"));
    }
}
