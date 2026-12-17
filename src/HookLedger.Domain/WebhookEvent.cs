namespace HookLedger.Domain;

/// <summary>
/// A webhook exactly as a provider sent it, before any processing.
/// Signature checks and storage arrive in block 2.
/// </summary>
public sealed record WebhookEvent(
    PaymentProvider Provider,
    string ProviderEventId,
    string EventType,
    string? CustomerRef,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    string RawPayload)
{
    /// <summary>
    /// Providers retry webhooks, so the same event can arrive more than once.
    /// This key is unique per provider event and becomes a unique constraint in the ledger.
    /// </summary>
    public string IdempotencyKey => $"{Provider.ToString().ToLowerInvariant()}:{ProviderEventId}";
}
