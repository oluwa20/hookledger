using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HookLedger.Data;
using HookLedger.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HookLedger.Api;

/// <summary>Bound from the "Demo" section.</summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    /// <summary>Serves the public demo page and its endpoints.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Sample events one visitor (by IP address) can send each minute.</summary>
    public int WritesPerMinute { get; set; } = 12;

    /// <summary>Status checks one visitor can make each minute; the page polls every couple of seconds.</summary>
    public int ReadsPerMinute { get; set; } = 120;

    /// <summary>Sample events everyone together can send in an hour, so a flood can't run up the bill.</summary>
    public int EventsPerHour { get; set; } = 500;

    /// <summary>Demo rows older than this are deleted.</summary>
    public TimeSpan KeepFor { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>
/// The public demo. A visitor asks for a sample Stripe event; the server builds it, signs it with the
/// real Stripe secret and sends it through the same intake as a real webhook, so the signature check,
/// the duplicate check, the queue and the worker all run for real. The secret never leaves the server,
/// visitors can only read demo payments (ch_demo_...), and demo rows are deleted after an hour.
/// </summary>
public static partial class DemoEndpoints
{
    public const string WritePolicy = "demo-writes";
    public const string ReadPolicy = "demo-reads";
    public const string RefPrefix = "ch_demo_";
    public const string EventPrefix = "evt_demo_";

    private const long AmountMinor = 4200;

    // Cleanup runs on writes, at most once a minute per replica.
    private static long s_lastCleanupTicks;

    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        var demo = app.MapGroup("/demo").AddEndpointFilter(RequireEnabledAsync);

        demo.MapPost("/payments", StartAsync).RequireRateLimiting(WritePolicy);
        demo.MapPost("/payments/{paymentRef}/resend", ResendAsync).RequireRateLimiting(WritePolicy);
        demo.MapPost("/payments/{paymentRef}/charge", SendLateChargeAsync).RequireRateLimiting(WritePolicy);
        demo.MapGet("/payments/{paymentRef}", GetAsync).RequireRateLimiting(ReadPolicy);

        return app;
    }

    public sealed record StartRequest(string? Scenario);

    private static async ValueTask<object?> RequireEnabledAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<DemoOptions>>().Value;
        return options.Enabled ? await next(context).ConfigureAwait(false) : Results.NotFound();
    }

    // "charge" sends a normal successful payment; "refund-first" sends the refund before the charge.
    private static async Task<IResult> StartAsync(
        StartRequest? request,
        WebhookIntake intake,
        LedgerDbContext db,
        TimeProvider clock,
        IOptions<DemoOptions> options,
        CancellationToken cancellationToken)
    {
        var scenario = request?.Scenario ?? "charge";
        if (scenario is not ("charge" or "refund-first"))
        {
            return Results.Problem(title: "Unknown scenario", detail: "Use \"charge\" or \"refund-first\".", statusCode: StatusCodes.Status400BadRequest);
        }

        if (await IsBusyAsync(db, clock, options.Value, cancellationToken).ConfigureAwait(false))
        {
            return Busy();
        }

        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var now = clock.GetUtcNow();

        // A refund that turns up first still happened after the charge, so the charge is dated earlier.
        var body = scenario == "charge"
            ? ChargeEvent(id, now)
            : RefundEvent(id, now);

        var result = await SendAsync(intake, body, now, cancellationToken).ConfigureAwait(false);
        return Reply(result, RefPrefix + id, scenario == "charge" ? "charge.succeeded" : "charge.refunded");
    }

    // Sends the first event of a run again, byte for byte, as a provider does when it retries.
    private static async Task<IResult> ResendAsync(
        string paymentRef,
        WebhookIntake intake,
        LedgerDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (DemoId(paymentRef) is not { } id)
        {
            return Results.NotFound();
        }

        var first = await db.ReceivedWebhooks.AsNoTracking()
            .Where(w => w.ProviderEventId.StartsWith(EventPrefix + id + "_"))
            .OrderBy(w => w.Id)
            .Select(w => new { w.RawPayload, w.EventType })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (first is null)
        {
            return Results.NotFound();
        }

        var result = await SendAsync(intake, first.RawPayload, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return Reply(result, paymentRef, first.EventType);
    }

    // The second half of the refund-first run: the charge the refund was waiting for.
    private static async Task<IResult> SendLateChargeAsync(
        string paymentRef,
        WebhookIntake intake,
        LedgerDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (DemoId(paymentRef) is not { } id)
        {
            return Results.NotFound();
        }

        var refundId = $"{EventPrefix}{id}_refund";
        var refund = await db.ReceivedWebhooks.AsNoTracking()
            .Where(w => w.ProviderEventId == refundId)
            .Select(w => new { w.OccurredAt })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (refund is null)
        {
            return Results.NotFound();
        }

        var now = clock.GetUtcNow();
        var body = ChargeEvent(id, refund.OccurredAt - TimeSpan.FromMinutes(1));
        var result = await SendAsync(intake, body, now, cancellationToken).ConfigureAwait(false);
        return Reply(result, paymentRef, "charge.succeeded");
    }

    private static async Task<IResult> GetAsync(string paymentRef, LedgerDbContext db, CancellationToken cancellationToken)
    {
        if (DemoId(paymentRef) is not { } id)
        {
            return Results.NotFound();
        }

        var events = await db.ReceivedWebhooks.AsNoTracking()
            .Where(w => w.ProviderEventId.StartsWith(EventPrefix + id + "_"))
            .OrderBy(w => w.Id)
            .Select(w => new DemoEvent(
                w.ProviderEventId,
                w.EventType,
                w.Status.ToString(),
                w.Attempts,
                w.ReceivedAt,
                w.ProcessedAt,
                w.LastError))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (events.Count == 0)
        {
            return Results.NotFound();
        }

        var payment = await db.Payments.AsNoTracking()
            .Where(p => p.Provider == PaymentProvider.Stripe && p.PaymentRef == paymentRef)
            .Select(p => new DemoPayment(p.Status.ToString(), p.AmountMinor, p.RefundedMinor, p.Currency, p.UpdatedAt))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(new DemoView(paymentRef, payment, events));
    }

    public sealed record DemoView(string PaymentRef, DemoPayment? Payment, IReadOnlyList<DemoEvent> Events);

    public sealed record DemoPayment(string Status, long AmountMinor, long RefundedMinor, string Currency, DateTimeOffset UpdatedAt);

    public sealed record DemoEvent(
        string EventId,
        string Type,
        string Status,
        int Attempts,
        DateTimeOffset ReceivedAt,
        DateTimeOffset? ProcessedAt,
        string? Note);

    public sealed record DemoSendResult(string PaymentRef, string EventType, string Result, int HttpStatus);

    private static async Task<IntakeResult> SendAsync(WebhookIntake intake, string body, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var secret = intake.SecretFor(PaymentProvider.Stripe);
        var bytes = Encoding.UTF8.GetBytes(body);
        string? header = null;

        if (!string.IsNullOrEmpty(secret))
        {
            // The same scheme Stripe uses: HMAC-SHA256 over "timestamp.body".
            var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
            header = $"t={timestamp},v1={Convert.ToHexStringLower(hash)}";
        }

        return await intake.ReceiveAsync(PaymentProvider.Stripe, bytes, header, eventNameHeader: null, cancellationToken).ConfigureAwait(false);
    }

    private static IResult Reply(IntakeResult result, string paymentRef, string eventType)
    {
        if (result.IsProblem)
        {
            // Only a missing secret is expected here; the page says the demo is switched off.
            return Results.Problem(
                title: result.StatusCode == StatusCodes.Status503ServiceUnavailable ? "The demo isn't available right now" : result.ProblemTitle,
                statusCode: result.StatusCode == StatusCodes.Status503ServiceUnavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError);
        }

        return Results.Json(new DemoSendResult(paymentRef, eventType, result.Status!, result.StatusCode), statusCode: StatusCodes.Status200OK);
    }

    private static IResult Busy() =>
        Results.Problem(
            title: "The demo is busy",
            detail: "Lots of people are trying it right now. Give it a few minutes.",
            statusCode: StatusCodes.Status429TooManyRequests);

    // Deletes old demo rows, then says whether this hour's allowance is used up. DateTimeOffset
    // can't be compared in SQL on SQLite (the tests), so the dates are checked here; the demo
    // rows are few because they are deleted after an hour.
    private static async Task<bool> IsBusyAsync(LedgerDbContext db, TimeProvider clock, DemoOptions options, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var demoEvents = await db.ReceivedWebhooks.AsNoTracking()
            .Where(w => w.ProviderEventId.StartsWith(EventPrefix))
            .Select(w => new { w.Id, w.ReceivedAt })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var last = Interlocked.Read(ref s_lastCleanupTicks);
        if (now.UtcTicks - last > TimeSpan.TicksPerMinute
            && Interlocked.CompareExchange(ref s_lastCleanupTicks, now.UtcTicks, last) == last)
        {
            var cutoff = now - options.KeepFor;
            var oldEvents = demoEvents.Where(e => e.ReceivedAt < cutoff).Select(e => e.Id).ToList();
            if (oldEvents.Count > 0)
            {
                await db.ReceivedWebhooks.Where(w => oldEvents.Contains(w.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }

            var oldPayments = (await db.Payments.AsNoTracking()
                    .Where(p => p.PaymentRef.StartsWith(RefPrefix))
                    .Select(p => new { p.Id, p.UpdatedAt })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false))
                .Where(p => p.UpdatedAt < cutoff)
                .Select(p => p.Id)
                .ToList();
            if (oldPayments.Count > 0)
            {
                await db.Payments.Where(p => oldPayments.Contains(p.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var hourAgo = now - TimeSpan.FromHours(1);
        return demoEvents.Count(e => e.ReceivedAt >= hourAgo) >= options.EventsPerHour;
    }

    /// <summary>For tests: lets the next write run the cleanup straight away.</summary>
    public static void ResetCleanupClock() => Interlocked.Exchange(ref s_lastCleanupTicks, 0);

    private static string? DemoId(string paymentRef)
    {
        var match = DemoRef().Match(paymentRef);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("^ch_demo_([0-9a-f]{16})$", RegexOptions.CultureInvariant)]
    private static partial Regex DemoRef();

    private static string ChargeEvent(string id, DateTimeOffset at) =>
        StripeEvent($"{EventPrefix}{id}_charge", "charge.succeeded", id, at, refunded: 0);

    private static string RefundEvent(string id, DateTimeOffset at) =>
        StripeEvent($"{EventPrefix}{id}_refund", "charge.refunded", id, at, refunded: AmountMinor);

    // Only fixed text and numbers go in, so nothing needs escaping.
    private static string StripeEvent(string eventId, string type, string id, DateTimeOffset at, long refunded) =>
        "{\"id\":\"" + eventId + "\",\"object\":\"event\",\"type\":\"" + type + "\",\"created\":"
        + at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
        + ",\"livemode\":false,\"data\":{\"object\":{\"id\":\"" + RefPrefix + id + "\",\"object\":\"charge\",\"amount\":"
        + AmountMinor.ToString(CultureInfo.InvariantCulture)
        + ",\"amount_refunded\":" + refunded.ToString(CultureInfo.InvariantCulture)
        + ",\"currency\":\"usd\",\"customer\":\"cus_demo\"}}}";
}
