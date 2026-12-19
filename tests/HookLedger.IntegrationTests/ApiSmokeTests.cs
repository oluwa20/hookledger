using System.Net;

namespace HookLedger.IntegrationTests;

public class ApiSmokeTests(HookLedgerApiFactory factory) : IClassFixture<HookLedgerApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Healthz_returns_200()
    {
        var response = await _client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readyz_returns_200_when_a_signing_secret_is_set()
    {
        var response = await _client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readyz_returns_503_without_signing_secrets()
    {
        using var unconfigured = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Webhooks:Stripe:SigningSecret", "");
            builder.UseSetting("Webhooks:LemonSqueezy:SigningSecret", "");
        });
        using var client = unconfigured.CreateClient();

        var ready = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);
        var live = await client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Unknown_provider_returns_404()
    {
        using var request = Signing.Post("/webhooks/paypal", "{}");
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
