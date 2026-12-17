using System.Security.Cryptography;
using System.Text;
using HookLedger.Data;
using HookLedger.Domain;
using Microsoft.EntityFrameworkCore;

namespace HookLedger.Api;

/// <summary>
/// Look-up and replay endpoints for whoever runs HookLedger. They answer only when an admin key
/// is configured and sent in X-Admin-Key. Block 9 replaces the key with Entra ID sign-in.
/// </summary>
public static class AdminEndpoints
{
    public const string KeyHeader = "X-Admin-Key";

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").AddEndpointFilter(RequireAdminKeyAsync);

        admin.MapGet("/payments/{provider}/{paymentRef}", GetPaymentAsync);
        admin.MapGet("/events", ListEventsAsync);
        admin.MapPost("/events/{id:long}/replay", ReplayAsync);

        return app;
    }

    private static async ValueTask<object?> RequireAdminKeyAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var configured = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Admin:ApiKey"];
        if (string.IsNullOrEmpty(configured))
        {
            // No key set means the admin endpoints don't exist.
            return Results.NotFound();
        }

        var sent = context.HttpContext.Request.Headers[KeyHeader].ToString();
        var matches = CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(sent)),
            SHA256.HashData(Encoding.UTF8.GetBytes(configured)));

        return matches ? await next(context).ConfigureAwait(false) : Results.Unauthorized();
    }

    private static async Task<IResult> GetPaymentAsync(string provider, string paymentRef, LedgerDbContext db, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<PaymentProvider>(provider, ignoreCase: true, out var p) || !Enum.IsDefined(p))
        {
            return Results.NotFound();
        }

        var payment = await db.Payments.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Provider == p && x.PaymentRef == paymentRef, cancellationToken)
            .ConfigureAwait(false);

        var events = await db.ReceivedWebhooks.AsNoTracking()
            .Where(w => w.Provider == p && w.PaymentRef == paymentRef)
            .OrderBy(w => w.Id)
            .Select(w => new EventSummary(w.Id, w.ProviderEventId, w.EventType, w.Status.ToString(), w.Attempts, w.LastError))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (payment is null && events.Count == 0)
        {
            return Results.NotFound();
        }

        return Results.Ok(new
        {
            provider = p.ToString(),
            paymentRef,
            status = payment?.Status.ToString() ?? "NotYetSeen",
            amountMinor = payment?.AmountMinor,
            refundedMinor = payment?.RefundedMinor,
            currency = payment?.Currency,
            customerRef = payment?.CustomerRef,
            events,
        });
    }

    private static async Task<IResult> ListEventsAsync(string? status, LedgerDbContext db, CancellationToken cancellationToken)
    {
        var query = db.ReceivedWebhooks.AsNoTracking();

        if (!string.IsNullOrEmpty(status))
        {
            if (!Enum.TryParse<WebhookStatus>(status, ignoreCase: true, out var s) || !Enum.IsDefined(s))
            {
                return Results.Problem(title: "Unknown status", detail: $"Use one of: {string.Join(", ", Enum.GetNames<WebhookStatus>())}.", statusCode: StatusCodes.Status400BadRequest);
            }

            query = query.Where(w => w.Status == s);
        }

        var events = await query
            .OrderByDescending(w => w.Id)
            .Take(100)
            .Select(w => new EventSummary(w.Id, w.ProviderEventId, w.EventType, w.Status.ToString(), w.Attempts, w.LastError))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(events);
    }

    private static async Task<IResult> ReplayAsync(long id, LedgerProcessor processor, IWebhookNotifier notifier, CancellationToken cancellationToken)
    {
        if (!await processor.ResetForReplayAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        try
        {
            await notifier.EnqueueAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The event is already reset to pending, so the sweep picks it up after its grace period.
        }

        return Results.Accepted(value: new { id, status = "queued for replay" });
    }

    private sealed record EventSummary(long Id, string ProviderEventId, string EventType, string Status, int Attempts, string? Note);
}
