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
    public async Task Unknown_provider_returns_404()
    {
        using var request = Signing.Post("/webhooks/paypal", "{}");
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
