using HookLedger.Domain;
using HookLedger.Domain.Parsing;
using HookLedger.Domain.Signatures;
using Microsoft.Extensions.Options;

namespace HookLedger.Api;

public static class WebhookEndpoints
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

        var response = new { status = result.Status, key = result.Key };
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
