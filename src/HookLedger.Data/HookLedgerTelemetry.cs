using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace HookLedger.Data;

/// <summary>
/// Traces and metrics for the whole pipeline. One trace follows an event from the intake request,
/// through the queue (the trace id rides in the message), to the worker applying it to the ledger.
/// </summary>
public static class HookLedgerTelemetry
{
    public const string Name = "HookLedger";

    public static readonly ActivitySource Source = new(Name);

    private static readonly Meter LedgerMeter = new(Name);

    /// <summary>Webhooks received, tagged with provider and result (accepted, duplicate, rejected, unreadable).</summary>
    public static readonly Counter<long> WebhooksReceived =
        LedgerMeter.CreateCounter<long>("hookledger.webhooks.received", unit: "{webhook}", description: "Webhooks received by the intake API");

    /// <summary>Events processed by the worker, tagged with outcome (applied, parked, ignored, failed ...).</summary>
    public static readonly Counter<long> EventsProcessed =
        LedgerMeter.CreateCounter<long>("hookledger.events.processed", unit: "{event}", description: "Events the worker processed, by outcome");

    /// <summary>
    /// Adds OpenTelemetry tracing and metrics. Data goes to Application Insights when
    /// APPLICATIONINSIGHTS_CONNECTION_STRING is set (it is in Azure); locally nothing is exported.
    /// </summary>
    public static IServiceCollection AddHookLedgerTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        Action<TracerProviderBuilder>? configureTracing = null)
    {
        // Demo traffic is tiny, so keep every trace by default. The workspace's daily cap is the backstop.
        var sampleRatio = configuration.GetValue("Telemetry:SampleRatio", 1.0);

        var otel = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing.AddSource(Name)
                    .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(sampleRatio)));
                configureTracing?.Invoke(tracing);
            })
            .WithMetrics(metrics => metrics.AddMeter(Name));

        var connectionString = configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            otel.UseAzureMonitorExporter(options => options.ConnectionString = connectionString);
        }

        return services;
    }
}
