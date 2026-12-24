using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace HookLedger.Api;

/// <summary>
/// Readiness: the replica has its signing secrets (from Key Vault in Azure) and can verify webhooks.
/// It deliberately doesn't touch the database or the queue: probes run every few seconds, and a
/// database check would add steady load to a small database for no gain.
/// </summary>
public sealed class ConfigReadyCheck(IOptions<WebhookOptions> options) : IHealthCheck
{
    public const string Tag = "ready";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var configured = !string.IsNullOrEmpty(settings.Stripe.SigningSecret)
            || !string.IsNullOrEmpty(settings.LemonSqueezy.SigningSecret);

        return Task.FromResult(configured
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("No webhook signing secret is configured."));
    }
}
