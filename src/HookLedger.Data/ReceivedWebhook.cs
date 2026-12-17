using HookLedger.Domain;

namespace HookLedger.Data;

/// <summary>One row per provider event, stored exactly as received.</summary>
public class ReceivedWebhook
{
    public long Id { get; set; }

    public PaymentProvider Provider { get; set; }

    public required string ProviderEventId { get; set; }

    public required string EventType { get; set; }

    public string? CustomerRef { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public required string RawPayload { get; set; }

    public static ReceivedWebhook From(WebhookEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        return new ReceivedWebhook
        {
            Provider = evt.Provider,
            ProviderEventId = evt.ProviderEventId,
            EventType = evt.EventType,
            CustomerRef = evt.CustomerRef,
            OccurredAt = evt.OccurredAt,
            ReceivedAt = evt.ReceivedAt,
            RawPayload = evt.RawPayload,
        };
    }
}
