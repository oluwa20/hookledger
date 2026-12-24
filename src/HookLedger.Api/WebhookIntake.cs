using HookLedger.Data;
using HookLedger.Domain;
using HookLedger.Domain.Parsing;
using HookLedger.Domain.Signatures;
using Microsoft.Extensions.Options;

namespace HookLedger.Api;

/// <summary>What intake decided about one delivery.</summary>
public sealed record IntakeResult(int StatusCode, string? Status, string? Key, string? ProblemTitle, string? ProblemDetail)
{
    public bool IsProblem => ProblemTitle is not null;

    public static IntakeResult Problem(int statusCode, string title, string? detail = null) =>
        new(statusCode, null, null, title, detail);
}

/// <summary>
/// The intake pipeline: verify the signature, parse, store once, queue. The webhook endpoint and the
/// public demo both go through it, so the demo shows the real path, signature check included.
/// </summary>
public sealed partial class WebhookIntake(
    WebhookLedger ledger,
    IWebhookNotifier notifier,
    IOptions<WebhookOptions> options,
    TimeProvider clock,
    ILogger<WebhookIntake> logger)
{
    // 202: new event stored. 200: a retry of an event already stored.
    // 401: signature missing, wrong or too old. 400: signed but unreadable. 503: no secret configured.
    public async Task<IntakeResult> ReceiveAsync(
        PaymentProvider provider,
        byte[] body,
        string? signatureHeader,
        string? eventNameHeader,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);

        var settings = options.Value;
        var secret = SecretFor(provider);
        if (string.IsNullOrEmpty(secret))
        {
            Log.SecretMissing(logger, provider);
            return IntakeResult.Problem(StatusCodes.Status503ServiceUnavailable, "Provider not configured", $"No signing secret is set for {provider}.");
        }

        var now = clock.GetUtcNow();
        var signature = provider switch
        {
            PaymentProvider.Stripe => StripeSignatureVerifier.Verify(
                body,
                signatureHeader,
                secret,
                now,
                TimeSpan.FromSeconds(settings.Stripe.ToleranceSeconds)),
            _ => LemonSqueezySignatureVerifier.Verify(body, signatureHeader, secret),
        };

        if (signature != SignatureResult.Valid)
        {
            Log.Rejected(logger, provider, signature);
            CountReceived(provider, "rejected");
            return IntakeResult.Problem(StatusCodes.Status401Unauthorized, "Invalid signature", "The webhook signature could not be verified.");
        }

        WebhookEvent evt;
        try
        {
            evt = provider switch
            {
                PaymentProvider.Stripe => StripeEventParser.Parse(body, now),
                _ => LemonSqueezyEventParser.Parse(body, eventNameHeader, now),
            };
        }
        catch (WebhookPayloadException ex)
        {
            CountReceived(provider, "unreadable");
            return IntakeResult.Problem(StatusCodes.Status400BadRequest, "Unreadable event", ex.Message);
        }

        var result = await ledger.RecordAsync(evt, cancellationToken).ConfigureAwait(false);
        Log.Recorded(logger, provider, evt.ProviderEventId, evt.EventType, result.Outcome);
        var accepted = result.Outcome == RecordOutcome.Recorded;
        CountReceived(provider, accepted ? "accepted" : "duplicate");

        // Tags on the request span, so App Insights can find the request for a given event.
        var activity = System.Diagnostics.Activity.Current;
        activity?.SetTag("hookledger.provider", provider.ToString());
        activity?.SetTag("hookledger.event_type", evt.EventType);
        activity?.SetTag("hookledger.webhook_id", result.Id);
        activity?.SetTag("hookledger.duplicate", !accepted);

        if (accepted)
        {
            try
            {
                await notifier.EnqueueAsync(result.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The event is safely stored. The worker's sweep finds pending events that were never queued,
                // so the provider still gets a success and doesn't need to retry.
                Log.EnqueueFailed(logger, ex, result.Id);
            }
        }

        return accepted
            ? new IntakeResult(StatusCodes.Status202Accepted, "accepted", evt.IdempotencyKey, null, null)
            : new IntakeResult(StatusCodes.Status200OK, "duplicate", evt.IdempotencyKey, null, null);
    }

    /// <summary>The signing secret for a provider, or null when none is configured.</summary>
    public string? SecretFor(PaymentProvider provider) => provider switch
    {
        PaymentProvider.Stripe => options.Value.Stripe.SigningSecret,
        PaymentProvider.LemonSqueezy => options.Value.LemonSqueezy.SigningSecret,
        _ => null,
    };

    private static void CountReceived(PaymentProvider provider, string result) =>
        HookLedgerTelemetry.WebhooksReceived.Add(
            1,
            new KeyValuePair<string, object?>("provider", provider.ToString()),
            new KeyValuePair<string, object?>("result", result));

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} event {EventId} ({EventType}): {Outcome}")]
        public static partial void Recorded(ILogger logger, PaymentProvider provider, string eventId, string eventType, RecordOutcome outcome);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} webhook rejected: {Reason}")]
        public static partial void Rejected(ILogger logger, PaymentProvider provider, SignatureResult reason);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Event {WebhookId} stored but not queued; the sweep will pick it up")]
        public static partial void EnqueueFailed(ILogger logger, Exception exception, long webhookId);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Provider} webhook refused: no signing secret configured")]
        public static partial void SecretMissing(ILogger logger, PaymentProvider provider);
    }
}
