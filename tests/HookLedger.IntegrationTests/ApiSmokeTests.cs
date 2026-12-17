using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HookLedger.IntegrationTests;

public class ApiSmokeTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Healthz_returns_200()
    {
        var response = await _client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("stripe")]
    [InlineData("lemonsqueezy")]
    public async Task Known_provider_webhook_is_not_implemented_yet(string provider)
    {
        using var body = new StringContent("{}");
        var response = await _client.PostAsync(new Uri($"/webhooks/{provider}", UriKind.Relative), body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_provider_returns_404()
    {
        using var body = new StringContent("{}");
        var response = await _client.PostAsync(new Uri("/webhooks/paypal", UriKind.Relative), body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
