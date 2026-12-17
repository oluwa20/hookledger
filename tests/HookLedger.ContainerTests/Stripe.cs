using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace HookLedger.ContainerTests;

internal static class Stripe
{
    public static string Charge(string eventId, string type, string chargeId, long refunded = 0) =>
        """{"id":"__E__","object":"event","type":"__T__","created":1797481800,"data":{"object":{"id":"__C__","object":"charge","amount":2500,"amount_refunded":__R__,"currency":"usd","customer":"cus_42"}}}"""
            .Replace("__E__", eventId, StringComparison.Ordinal)
            .Replace("__T__", type, StringComparison.Ordinal)
            .Replace("__C__", chargeId, StringComparison.Ordinal)
            .Replace("__R__", refunded.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public static HttpRequestMessage Signed(string body)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var hash = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(ContainersFixture.StripeSecret),
            Encoding.UTF8.GetBytes($"{timestamp}.{body}")));

        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/webhooks/stripe", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={hash}");
        return request;
    }
}
