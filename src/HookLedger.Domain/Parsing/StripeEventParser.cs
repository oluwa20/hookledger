using System.Text;
using System.Text.Json;

namespace HookLedger.Domain.Parsing;

/// <summary>Reads a Stripe event. Stripe gives every event a unique id ("evt_..."), reused on retries.</summary>
public static class StripeEventParser
{
    public static WebhookEvent Parse(ReadOnlyMemory<byte> body, DateTimeOffset receivedAt)
    {
        using var document = JsonHelpers.ParseDocument(body);
        var root = document.RootElement;

        var id = JsonHelpers.RequiredString(root, "id");
        var type = JsonHelpers.RequiredString(root, "type");

        var created = JsonHelpers.Child(root, "created");
        var occurredAt = created is { ValueKind: JsonValueKind.Number } c && c.TryGetInt64(out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : receivedAt;

        var dataObject = JsonHelpers.Child(root, "data") is { } data ? JsonHelpers.Child(data, "object") : null;
        var customerRef = CustomerRef(dataObject);

        return new WebhookEvent(
            PaymentProvider.Stripe,
            id,
            type,
            customerRef,
            occurredAt,
            receivedAt,
            Encoding.UTF8.GetString(body.Span));
    }

    // "customer" is an id string, an expanded object, or absent depending on the event.
    private static string? CustomerRef(JsonElement? dataObject)
    {
        if (dataObject is not { } obj)
        {
            return null;
        }

        if (JsonHelpers.Child(obj, "object") is { ValueKind: JsonValueKind.String } kind && kind.GetString() == "customer")
        {
            return JsonHelpers.ScalarText(JsonHelpers.Child(obj, "id"));
        }

        return JsonHelpers.Child(obj, "customer") switch
        {
            { ValueKind: JsonValueKind.String } customer => customer.GetString(),
            { ValueKind: JsonValueKind.Object } customer => JsonHelpers.ScalarText(JsonHelpers.Child(customer, "id")),
            _ => null,
        };
    }
}
