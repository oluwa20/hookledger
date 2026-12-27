using System.ComponentModel;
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

    private const string PaymentExample =
        """
        {
          "provider": "Stripe", "paymentRef": "ch_1QExample", "status": "Refunded",
          "amountMinor": 4200, "refundedMinor": 4200, "currency": "usd", "customerRef": "cus_Example",
          "events": [
            { "id": 127, "providerEventId": "evt_1QRefund", "eventType": "charge.refunded", "status": "Applied", "attempts": 2, "note": null },
            { "id": 128, "providerEventId": "evt_1QCharge", "eventType": "charge.succeeded", "status": "Applied", "attempts": 1, "note": null }
          ]
        }
        """;

    private const string EventsExample =
        """
        [
          { "id": 129, "providerEventId": "evt_1QEarly", "eventType": "charge.refunded", "status": "Parked", "attempts": 1, "note": "Refund arrived before its payment." }
        ]
        """;

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").AddEndpointFilter(RequireAdminKeyAsync).WithTags(ApiDocs.AdminTag);

        admin.MapGet("/payments/{provider}/{paymentRef}", GetPaymentAsync)
            .WithName("GetPayment")
            .WithSummary("Look up a payment")
            .WithDescription("The payment's current state and every event behind it, oldest first.")
            .Produces<PaymentDetails>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .NeedsAdminKey()
            .Takes("provider", "Who took the payment.", "stripe", "stripe", "lemonsqueezy")
            .Takes("paymentRef", "The provider's id for the payment.", "ch_1QExample")
            .Answers(StatusCodes.Status200OK, "The payment and its events.", PaymentExample)
            .Answers(StatusCodes.Status404NotFound, "No payment and no events with that id.");

        admin.MapGet("/events", ListEventsAsync)
            .WithName("ListEvents")
            .WithSummary("List recent events")
            .WithDescription("The newest 100 events, newest first. Add a status to narrow it down, such as the ones that failed.")
            .Produces<IReadOnlyList<EventSummary>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .NeedsAdminKey()
            .Takes("status", "Only events in this state. Leave it out for all of them.", null, [.. Enum.GetNames<WebhookStatus>()])
            .Answers(StatusCodes.Status200OK, "The events.", EventsExample)
            .Answers(StatusCodes.Status400BadRequest, "Unknown status.");

        admin.MapPost("/events/{id:long}/replay", ReplayAsync)
            .WithName("ReplayEvent")
            .WithSummary("Replay an event")
            .WithDescription("Sends a stored event back through the worker, for example after fixing what made it fail. The payment rules give the same result however often an event runs.")
            .Produces<ReplayReceipt>(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .NeedsAdminKey()
            .Takes("id", "The event's id in HookLedger, from the events list.")
            .Answers(StatusCodes.Status202Accepted, "Back in the queue.", """{ "id": 128, "status": "queued for replay" }""")
            .Answers(StatusCodes.Status404NotFound, "No event with that id.");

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

        return Results.Ok(new PaymentDetails(
            p.ToString(),
            paymentRef,
            payment?.Status.ToString() ?? "NotYetSeen",
            payment?.AmountMinor,
            payment?.RefundedMinor,
            payment?.Currency,
            payment?.CustomerRef,
            events));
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

        return Results.Accepted(value: new ReplayReceipt(id, "queued for replay"));
    }

    public sealed record PaymentDetails(
        string Provider,
        string PaymentRef,
        [property: Description("NotYetSeen when only an early event, such as a refund, has arrived.")] string Status,
        [property: Description("In the currency's smallest unit, so 4200 is $42.00.")] long? AmountMinor,
        [property: Description("How much of it has been refunded, in the same unit.")] long? RefundedMinor,
        string? Currency,
        string? CustomerRef,
        IReadOnlyList<EventSummary> Events);

    public sealed record EventSummary(
        long Id,
        string ProviderEventId,
        string EventType,
        [property: Description("Pending, Applied, Ignored, Parked or Failed.")] string Status,
        int Attempts,
        [property: Description("Why it was parked, ignored or failed, when there is something to say.")] string? Note);

    public sealed record ReplayReceipt(long Id, string Status);
}
