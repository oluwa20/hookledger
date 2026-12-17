using System.Text.Json;
using HookLedger.Domain.Parsing;

namespace HookLedger.Domain.Ledger;

/// <summary>
/// Turns a stored webhook into a payment change. Events that don't move money, such as
/// customer.updated, return null and are kept in the ledger as received but not applied.
/// </summary>
public static class PaymentChangeReader
{
    public static PaymentChange? Read(WebhookEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        using var document = JsonHelpers.ParseDocument(System.Text.Encoding.UTF8.GetBytes(evt.RawPayload));
        var root = document.RootElement;

        return evt.Provider switch
        {
            PaymentProvider.Stripe => Stripe(evt, root),
            PaymentProvider.LemonSqueezy => LemonSqueezy(evt, root),
            _ => null,
        };
    }

    private static PaymentChange? Stripe(WebhookEvent evt, JsonElement root)
    {
        var obj = JsonHelpers.Child(root, "data") is { } data ? JsonHelpers.Child(data, "object") : null;
        if (obj is not { } o)
        {
            return null;
        }

        return evt.EventType switch
        {
            "charge.succeeded" => new PaymentChange(
                PaymentChangeKind.Paid, Id(o), Long(o, "amount"), Currency(o), evt.CustomerRef, evt.OccurredAt),
            "charge.refunded" => new PaymentChange(
                PaymentChangeKind.Refunded, Id(o), Long(o, "amount_refunded"), Currency(o), evt.CustomerRef, evt.OccurredAt),
            "charge.dispute.created" => new PaymentChange(
                PaymentChangeKind.Disputed, JsonHelpers.RequiredString(o, "charge"), Long(o, "amount"), Currency(o), evt.CustomerRef, evt.OccurredAt),
            _ => null,
        };
    }

    private static PaymentChange? LemonSqueezy(WebhookEvent evt, JsonElement root)
    {
        if (JsonHelpers.Child(root, "data") is not { } data
            || JsonHelpers.Child(data, "attributes") is not { } attributes)
        {
            return null;
        }

        var orderRef = JsonHelpers.ScalarText(JsonHelpers.Child(data, "id"))
            ?? throw new WebhookPayloadException("Missing 'data.id'.");

        return evt.EventType switch
        {
            "order_created" => new PaymentChange(
                PaymentChangeKind.Paid, orderRef, Long(attributes, "total"), Currency(attributes), evt.CustomerRef, evt.OccurredAt),
            "order_refunded" => new PaymentChange(
                PaymentChangeKind.Refunded,
                orderRef,
                JsonHelpers.Child(attributes, "refunded_amount") is { ValueKind: JsonValueKind.Number }
                    ? Long(attributes, "refunded_amount")
                    : Long(attributes, "total"),
                Currency(attributes),
                evt.CustomerRef,
                evt.OccurredAt),
            _ => null,
        };
    }

    private static string Id(JsonElement obj) => JsonHelpers.RequiredString(obj, "id");

    private static string Currency(JsonElement obj) => JsonHelpers.RequiredString(obj, "currency").ToUpperInvariant();

    private static long Long(JsonElement obj, string property) =>
        JsonHelpers.Child(obj, property) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number)
            ? number
            : throw new WebhookPayloadException($"Missing '{property}'.");
}
