using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace HookLedger.IntegrationTests;

internal static class Signing
{
    public static HttpRequestMessage Stripe(string body, string secret = HookLedgerApiFactory.StripeSecret, DateTimeOffset? signedAt = null)
    {
        var timestamp = (signedAt ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var hash = Hmac(secret, $"{timestamp}.{body}");
        var request = Post("/webhooks/stripe", body);
        request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={hash}");
        return request;
    }

    public static HttpRequestMessage LemonSqueezy(string body, string secret = HookLedgerApiFactory.LemonSqueezySecret)
    {
        var request = Post("/webhooks/lemonsqueezy", body);
        request.Headers.Add("X-Signature", Hmac(secret, body));
        request.Headers.Add("X-Event-Name", "order_created");
        return request;
    }

    public static HttpRequestMessage Post(string path, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    private static string Hmac(string secret, string payload) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));
}
