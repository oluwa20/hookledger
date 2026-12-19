using HookLedger.Data;
using HookLedger.Domain;
using HookLedger.Domain.Parsing;
using HookLedger.Domain.Signatures;
using Microsoft.Extensions.Options;

namespace HookLedger.Api;

public static partial class WebhookEndpoints
{
    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/webhooks/{provider}", ReceiveAsync);
        return app;
    }

    // 202: new event stored. 200: a retry of an event already stored.
    // 401: signature missing, wrong or too old. 400: signed but unreadable. 404: unknown provider.
    private static async Task<IResult> ReceiveAsync(
        string provider,
        HttpRequest request,
        WebhookLedger ledger,
        IWebhookNotifier notifier,
        IOptions<WebhookOptions> options,
        TimeProvider clock,
        ILogger<WebhookLedger> logger,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<PaymentProvider>(provider, ignoreCase: true, out var paymentProvider)
            || !Enum.IsDefined(paymentProvider))
        {
            return Results.Problem(
                title: "Unknown provider",
                detail: $"'{provider}' is not a supported payment provider.",
                statusCode: StatusCodes.Status404NotFound);
        }

        var settings = options.Value;
        var secret = paymentProvider switch
        {
            PaymentProvider.Stripe => settings.Stripe.SigningSecret,
            PaymentProvider.LemonSqueezy => settings.LemonSqueezy.SigningSecret,
            _ => null,
        };

        if (string.IsNullOrEmpty(secret))
        {
            Log.SecretMissing(logger, paymentProvider);
            return Results.Problem(
                title: "Provider not configured",
                detail: $"No signing secret is set for {paymentProvider}.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var body = await ReadBodyAsync(request, settings.MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return Results.Problem(
                title: "Payload too large",
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var now = clock.GetUtcNow();
        var signature = paymentProvider switch
        {
            PaymentProvider.Stripe => StripeSignatureVerifier.Verify(
                body,
                request.Headers[StripeSignatureVerifier.HeaderName],
                secret,
                now,
                TimeSpan.FromSeconds(settings.Stripe.ToleranceSeconds)),
            _ => LemonSqueezySignatureVerifier.Verify(
                body,
                request.Headers[LemonSqueezySignatureVerifier.HeaderName],
                secret),
        };

        if (signature != SignatureResult.Valid)
        {
            Log.Rejected(logger, paymentProvider, signature);
            CountReceived(paymentProvider, "rejected");
            return Results.Problem(
                title: "Invalid signature",
                detail: "The webhook signature could not be verified.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        WebhookEvent evt;
        try
        {
            evt = paymentProvider switch
            {
                PaymentProvider.Stripe => StripeEventParser.Parse(body, now),
                _ => LemonSqueezyEventParser.Parse(body, request.Headers[LemonSqueezyEventParser.EventNameHeader], now),
            };
        }
        catch (WebhookPayloadException ex)
        {
            CountReceived(paymentProvider, "unreadable");
            return Results.Problem(
                title: "Unreadable event",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await ledger.RecordAsync(evt, cancellationToken).ConfigureAwait(false);
        Log.Recorded(logger, paymentProvider, evt.ProviderEventId, evt.EventType, result.Outcome);
        var accepted = result.Outcome == RecordOutcome.Recorded;
        CountReceived(paymentProvider, accepted ? "accepted" : "duplicate");

        // Tags on the request span, so App Insights can find the request for a given event.
        var activity = System.Diagnostics.Activity.Current;
        activity?.SetTag("hookledger.provider", paymentProvider.ToString());
        activity?.SetTag("hookledger.event_type", evt.EventType);
        activity?.SetTag("hookledger.webhook_id", result.Id);
        activity?.SetTag("hookledger.duplicate", !accepted);

        if (result.Outcome == RecordOutcome.Recorded)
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

        var response = new { status = result.Outcome == RecordOutcome.Recorded ? "accepted" : "duplicate", key = evt.IdempotencyKey };
        return result.Outcome == RecordOutcome.Recorded
            ? Results.Accepted(value: response)
            : Results.Ok(response);
    }

    private static void CountReceived(PaymentProvider provider, string result) =>
        HookLedgerTelemetry.WebhooksReceived.Add(
            1,
            new KeyValuePair<string, object?>("provider", provider.ToString()),
            new KeyValuePair<string, object?>("result", result));

    // Signatures cover the exact bytes sent, so the body is read raw, never re-serialised.
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        if (request.ContentLength > maxBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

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
