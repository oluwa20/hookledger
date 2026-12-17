using System.Text;

namespace HookLedger.Domain.Parsing;

/// <summary>
/// Reads a Lemon Squeezy event. Lemon Squeezy sends no event id, so HookLedger builds one from
/// the event name, the resource and its updated_at time. A retry sends the same body, so it gets
/// the same id; a genuine later change to the resource has a new updated_at, so it doesn't.
/// </summary>
public static class LemonSqueezyEventParser
{
    public const string EventNameHeader = "X-Event-Name";

    public static WebhookEvent Parse(ReadOnlyMemory<byte> body, string? eventNameHeader, DateTimeOffset receivedAt)
    {
        using var document = JsonHelpers.ParseDocument(body);
        var root = document.RootElement;

        var meta = JsonHelpers.Child(root, "meta")
            ?? throw new WebhookPayloadException("Missing 'meta'.");
        var data = JsonHelpers.Child(root, "data")
            ?? throw new WebhookPayloadException("Missing 'data'.");

        var eventName = JsonHelpers.ScalarText(JsonHelpers.Child(meta, "event_name")) ?? eventNameHeader;
        if (string.IsNullOrWhiteSpace(eventName))
        {
            throw new WebhookPayloadException("Missing 'meta.event_name'.");
        }

        var resourceType = JsonHelpers.RequiredString(data, "type");
        var resourceId = JsonHelpers.ScalarText(JsonHelpers.Child(data, "id"))
            ?? throw new WebhookPayloadException("Missing 'data.id'.");

        var attributes = JsonHelpers.Child(data, "attributes");
        var updatedAt = attributes is { } a
            ? JsonHelpers.Timestamp(JsonHelpers.Child(a, "updated_at")) ?? JsonHelpers.Timestamp(JsonHelpers.Child(a, "created_at"))
            : null;

        if (updatedAt is null)
        {
            throw new WebhookPayloadException("Missing 'data.attributes.updated_at'.");
        }

        var customerRef = attributes is { } attrs
            ? JsonHelpers.ScalarText(JsonHelpers.Child(attrs, "customer_id"))
            : null;

        var eventId = $"{eventName}:{resourceType}:{resourceId}:{updatedAt.Value.ToUnixTimeMilliseconds()}";

        return new WebhookEvent(
            PaymentProvider.LemonSqueezy,
            eventId,
            eventName,
            customerRef,
            updatedAt.Value,
            receivedAt,
            Encoding.UTF8.GetString(body.Span));
    }
}
