using System.Security.Cryptography;
using System.Text;

namespace HookLedger.Domain.Signatures;

/// <summary>
/// Checks the X-Signature header: the hex HMAC-SHA256 of the raw body, keyed with the webhook's signing secret.
/// </summary>
public static class LemonSqueezySignatureVerifier
{
    public const string HeaderName = "X-Signature";

    public static SignatureResult Verify(ReadOnlySpan<byte> body, string? header, string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);

        if (string.IsNullOrWhiteSpace(header))
        {
            return SignatureResult.MissingHeader;
        }

        if (!Hex.TryDecode(header.Trim(), out var received))
        {
            return SignatureResult.MalformedHeader;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);

        return CryptographicOperations.FixedTimeEquals(expected, received)
            ? SignatureResult.Valid
            : SignatureResult.Mismatch;
    }
}
