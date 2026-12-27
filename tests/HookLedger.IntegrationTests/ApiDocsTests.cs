using System.Net;
using System.Text.Json;
using HookLedger.Api;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace HookLedger.IntegrationTests;

/// <summary>The OpenAPI document and Swagger UI, both public.</summary>
public class ApiDocsTests(HookLedgerApiFactory factory) : IClassFixture<HookLedgerApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<string> GetAsync(string path) => _client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);

    private async Task<List<(string Method, string Path, JsonElement Operation)>> OperationsAsync()
    {
        var document = JsonDocument.Parse(await GetAsync("/openapi/v1.json"));
        return
        [
            .. from path in document.RootElement.GetProperty("paths").EnumerateObject()
               from operation in path.Value.EnumerateObject()
               select (operation.Name.ToUpperInvariant(), path.Name, operation.Value),
        ];
    }

    [Fact]
    public async Task Document_covers_every_endpoint()
    {
        var documented = (await OperationsAsync()).Select(o => $"{o.Method} {o.Path}").ToHashSet();

        var mapped = factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => !e.RoutePattern.RawText!.StartsWith("/openapi", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => $"{m} /{e.RoutePattern.RawText!.TrimStart('/').Replace(":long", "", StringComparison.Ordinal)}"))
            .ToHashSet();

        Assert.Equal(mapped.Order(StringComparer.Ordinal), documented.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_operation_is_described()
    {
        foreach (var (method, path, operation) in await OperationsAsync())
        {
            var name = $"{method} {path}";
            Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()), name);
            Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("description").GetString()), name);
            foreach (var response in operation.GetProperty("responses").EnumerateObject())
            {
                var meaning = response.Value.GetProperty("description").GetString()!;
                Assert.True(meaning.EndsWith('.'), $"{name} {response.Name}: \"{meaning}\" is still the default text");
            }
        }
    }

    [Fact]
    public async Task Only_the_admin_endpoints_ask_for_the_key_and_they_all_do()
    {
        foreach (var (_, path, operation) in await OperationsAsync())
        {
            Assert.Equal(path.StartsWith("/admin/", StringComparison.Ordinal), operation.TryGetProperty("security", out _));
        }

        var refused = await _client.GetAsync(new Uri("/admin/events", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Demo_page_lists_every_endpoint_and_links_it_in_Swagger()
    {
        var page = (await GetAsync("/index.html")).Replace("<wbr>", "", StringComparison.Ordinal);

        foreach (var (method, path, operation) in await OperationsAsync())
        {
            var tag = operation.GetProperty("tags")[0].GetString();
            var id = operation.GetProperty("operationId").GetString();
            Assert.Contains($"/swagger/index.html#/{tag}/{id}\"><span class=\"verb {method.ToLowerInvariant()}\">{method}</span><span class=\"path\">{path}</span>", page, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger/index.js")]
    [InlineData("/openapi/v1.json")]
    public async Task Docs_are_public_and_hold_no_secret(string path)
    {
        var body = await GetAsync(path);

        Assert.DoesNotContain(HookLedgerApiFactory.StripeSecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain(HookLedgerApiFactory.LemonSqueezySecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain(HookLedgerApiFactory.AdminKey, body, StringComparison.Ordinal);
    }

    // If a Swagger UI update changes this style, its logo turns black until the constant is updated.
    [Fact]
    public async Task Swagger_logo_style_is_the_one_the_policy_allows()
    {
        Assert.Contains($"\"{SecurityHeaders.SwaggerLogoStyle}\"", await GetAsync("/swagger/swagger-ui-standalone-preset.js"), StringComparison.Ordinal);

        var swagger = await _client.GetAsync(new Uri("/swagger/index.html", UriKind.Relative), Ct);
        var home = await _client.GetAsync(new Uri("/", UriKind.Relative), Ct);
        Assert.Contains("style-src 'self' 'sha256-RL3ie0nH+Lzz2YNqQN83mnU0J1ot4QL7b99vMdIX99w=';", Assert.Single(swagger.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
        Assert.Contains("style-src 'self';", Assert.Single(home.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
    }
}
