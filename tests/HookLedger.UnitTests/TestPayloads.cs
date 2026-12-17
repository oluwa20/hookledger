using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HookLedger.UnitTests;

internal static class TestPayloads
{
    // Test-only values. Real secrets come from user-secrets, .env or Key Vault.
    public const string Secret = "test-signing-secret";

    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-17T04:30:00Z", CultureInfo.InvariantCulture);

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    public static string StripeHeader(byte[] body, DateTimeOffset signedAt, string secret = Secret)
    {
        var timestamp = signedAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signed = Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray();
        var hash = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
        return $"t={timestamp},v1={hash}";
    }

    public static string LemonSqueezyHeader(byte[] body, string secret = Secret) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    public const string StripeChargeSucceeded = """
        {"id":"evt_1Abc","object":"event","type":"charge.succeeded","created":1797481800,
         "data":{"object":{"id":"ch_1","object":"charge","customer":"cus_42","amount":2500}}}
        """;

    public const string LemonSqueezyOrderCreated = """
        {"meta":{"event_name":"order_created","custom_data":{"plan":"pro"}},
         "data":{"type":"orders","id":"1","attributes":{"customer_id":7,
           "created_at":"2026-12-17T04:29:00.000000Z","updated_at":"2026-12-17T04:29:05.000000Z"}}}
        """;
}
