using System.ComponentModel;
using HookLedger.Domain;
using HookLedger.Domain.Parsing;
using HookLedger.Domain.Signatures;
using Microsoft.Extensions.Options;

namespace HookLedger.Api;

/// <summary>The answer to a webhook that was stored, or already had been.</summary>
public sealed record WebhookReceipt(
    [property: Description("accepted for a new event, duplicate for a retry.")] string Status,
    [property: Description("The key that keeps the event unique: the provider and its event id.")] string Key);

public static class WebhookEndpoints
{
    private const string StripeExample =
        """
        {
          "id": "evt_1QExample", "object": "event", "type": "charge.succeeded", "created": 1798113600,
          "data": { "object": { "id": "ch_1QExample", "object": "charge", "amount": 4200, "amount_refunded": 0, "currency": "usd", "customer": "cus_Example" } }
        }
        """;

    private const string LemonSqueezyExample =
        """
        {
          "meta": { "event_name": "order_created" },
          "data": { "type": "orders", "id": "1", "attributes": { "status": "paid", "total": 4200, "currency": "USD", "customer_id": 1, "created_at": "2026-12-24T12:00:00.000000Z", "updated_at": "2026-12-24T12:00:00.000000Z" } }
        }
        """;

    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/webhooks/{provider}", ReceiveAsync)
            .WithName("ReceiveWebhook")
            .WithTags(ApiDocs.WebhooksTag)
            .WithSummary("Receive a webhook")
            .WithDescription(
                """
                Checks the signature over the exact bytes sent, stores the event once and queues it for the worker.

                Only the provider can sign a call, so *Try it out* here answers 401. That is the signature check doing its job. To see a signed event go through, use the Demo endpoints.
                """)
            .Produces<WebhookReceipt>(StatusCodes.Status202Accepted)
            .Produces<WebhookReceipt>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .Takes("provider", "Who is sending the webhook.", "stripe", "stripe", "lemonsqueezy")
            .TakesHeader(StripeSignatureVerifier.HeaderName, "Stripe only. A timestamp and an HMAC-SHA256 of `timestamp.body`, as `t=...,v1=...`. Refused when it is more than five minutes old.")
            .TakesHeader(LemonSqueezySignatureVerifier.HeaderName, "Lemon Squeezy only. An HMAC-SHA256 of the body, in hex.")
            .TakesHeader(LemonSqueezyEventParser.EventNameHeader, "Lemon Squeezy only. The event name, such as `order_created`.")
            .TakesBody(
                "The event exactly as the provider sends it.",
                ("Stripe charge", StripeExample),
                ("Lemon Squeezy order", LemonSqueezyExample))
            .Answers(StatusCodes.Status202Accepted, "New event, stored and queued.", """{ "status": "accepted", "key": "stripe:evt_1QExample" }""")
            .Answers(StatusCodes.Status200OK, "A retry of an event already stored. Nothing is stored twice.", """{ "status": "duplicate", "key": "stripe:evt_1QExample" }""")
            .Answers(StatusCodes.Status400BadRequest, "Signed correctly, but not an event HookLedger can read.")
            .Answers(StatusCodes.Status401Unauthorized, "The signature is missing, wrong or too old.", """{ "title": "Invalid signature", "status": 401, "detail": "The webhook signature could not be verified." }""")
            .Answers(StatusCodes.Status404NotFound, "Unknown provider.", """{ "title": "Unknown provider", "status": 404, "detail": "'paypal' is not a supported payment provider." }""")
            .Answers(StatusCodes.Status413PayloadTooLarge, "The body is larger than HookLedger accepts.")
            .Answers(StatusCodes.Status503ServiceUnavailable, "No signing secret is set for this provider.");
        return app;
    }

    // 202: new event stored. 200: a retry of an event already stored.
    // 401: signature missing, wrong or too old. 400: signed but unreadable. 404: unknown provider.
    private static async Task<IResult> ReceiveAsync(
        string provider,
        HttpRequest request,
        WebhookIntake intake,
        IOptions<WebhookOptions> options,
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

        if (string.IsNullOrEmpty(intake.SecretFor(paymentProvider)))
        {
            // Answer before reading the body, as before.
            return ToResult(await intake.ReceiveAsync(paymentProvider, [], null, null, cancellationToken).ConfigureAwait(false));
        }

        var body = await ReadBodyAsync(request, options.Value.MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return Results.Problem(
                title: "Payload too large",
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var signatureHeader = paymentProvider == PaymentProvider.Stripe
            ? request.Headers[StripeSignatureVerifier.HeaderName].ToString()
            : request.Headers[LemonSqueezySignatureVerifier.HeaderName].ToString();

        var result = await intake.ReceiveAsync(
            paymentProvider,
            body,
            signatureHeader,
            request.Headers[LemonSqueezyEventParser.EventNameHeader].ToString(),
            cancellationToken).ConfigureAwait(false);

        return ToResult(result);
    }

    internal static IResult ToResult(IntakeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.IsProblem)
        {
            return Results.Problem(title: result.ProblemTitle, detail: result.ProblemDetail, statusCode: result.StatusCode);
        }

        var response = new WebhookReceipt(result.Status!, result.Key!);
        return result.StatusCode == StatusCodes.Status202Accepted
            ? Results.Accepted(value: response)
            : Results.Ok(response);
    }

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
}
