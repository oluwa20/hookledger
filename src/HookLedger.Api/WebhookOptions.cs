namespace HookLedger.Api;

/// <summary>
/// Bound from the "Webhooks" section. Locally the secrets come from user-secrets or .env;
/// in Azure they come from Key Vault. They are never committed.
/// </summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    public StripeOptions Stripe { get; set; } = new();

    public LemonSqueezyOptions LemonSqueezy { get; set; } = new();

    /// <summary>Bodies larger than this are refused before any work is done.</summary>
    public int MaxBodyBytes { get; set; } = 512 * 1024;

    public sealed class StripeOptions
    {
        public string? SigningSecret { get; set; }

        public int ToleranceSeconds { get; set; } = 300;
    }

    public sealed class LemonSqueezyOptions
    {
        public string? SigningSecret { get; set; }
    }
}
