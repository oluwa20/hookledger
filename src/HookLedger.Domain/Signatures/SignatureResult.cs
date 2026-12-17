namespace HookLedger.Domain.Signatures;

/// <summary>Outcome of checking a webhook signature. Only <see cref="Valid"/> lets an event in.</summary>
public enum SignatureResult
{
    Valid,
    MissingHeader,
    MalformedHeader,
    Expired,
    Mismatch,
}
