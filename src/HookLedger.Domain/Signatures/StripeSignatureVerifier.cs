using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HookLedger.Domain.Signatures;

/// <summary>
/// Checks the Stripe-Signature header: "t=timestamp,v1=hex[,v1=hex...]".
/// Stripe signs "{timestamp}.{raw body}" with HMAC-SHA256 and the endpoint's signing secret.
/// </summary>
public static class StripeSignatureVerifier
{
    public const string HeaderName = "Stripe-Signature";

    /// <summary>Stripe's own libraries reject signatures older than five minutes.</summary>
    public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(5);

    public static SignatureResult Verify(
        ReadOnlySpan<byte> body,
        string? header,
        string secret,
        DateTimeOffset now,
        TimeSpan tolerance)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);

        if (string.IsNullOrWhiteSpace(header))
        {
            return SignatureResult.MissingHeader;
        }

        long? timestamp = null;
        var candidates = new List<byte[]>();

        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var key = part[..separator];
            var value = part[(separator + 1)..];

            if (key == "t" && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var t))
            {
                timestamp = t;
            }
            else if (key == "v1" && Hex.TryDecode(value, out var signature))
            {
                candidates.Add(signature);
            }
        }

        if (timestamp is null || candidates.Count == 0)
        {
            return SignatureResult.MalformedHeader;
        }

        var signedAt = DateTimeOffset.FromUnixTimeSeconds(timestamp.Value);
        if ((now - signedAt).Duration() > tolerance)
        {
            return SignatureResult.Expired;
        }

        var prefix = Encoding.UTF8.GetBytes(timestamp.Value.ToString(CultureInfo.InvariantCulture) + ".");
        var signedPayload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signedPayload, 0);
        body.CopyTo(signedPayload.AsSpan(prefix.Length));

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signedPayload);

        // Stripe sends several v1 values while a secret is being rolled; any one may match.
        foreach (var candidate in candidates)
        {
            if (CryptographicOperations.FixedTimeEquals(expected, candidate))
            {
                return SignatureResult.Valid;
            }
        }

        return SignatureResult.Mismatch;
    }
}
