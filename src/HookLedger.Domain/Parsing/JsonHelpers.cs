using System.Globalization;
using System.Text.Json;

namespace HookLedger.Domain.Parsing;

internal static class JsonHelpers
{
    public static JsonDocument ParseDocument(ReadOnlyMemory<byte> body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new WebhookPayloadException("The body is not valid JSON.", ex);
        }
    }

    public static string RequiredString(JsonElement parent, string property)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()))
        {
            return value.GetString()!;
        }

        throw new WebhookPayloadException($"Missing '{property}'.");
    }

    public static JsonElement? Child(JsonElement parent, string property) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(property, out var value)
            ? value
            : null;

    /// <summary>Reads a string or number as text, for ids that providers send either way.</summary>
    public static string? ScalarText(JsonElement? element) => element?.ValueKind switch
    {
        JsonValueKind.String => element.Value.GetString(),
        JsonValueKind.Number => element.Value.GetRawText(),
        _ => null,
    };

    public static DateTimeOffset? Timestamp(JsonElement? element) =>
        ScalarText(element) is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
}
