using HookLedger.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace HookLedger.IntegrationTests;

/// <summary>
/// Runs the real API against an in-memory SQLite ledger, so the unique index is enforced by a database.
/// The container tests add PostgreSQL in Testcontainers for the full picture.
/// </summary>
public sealed class HookLedgerApiFactory : WebApplicationFactory<Program>
{
    // Test-only values. Real secrets come from user-secrets, .env or Key Vault.
    public const string StripeSecret = "test-stripe-secret";
    public const string LemonSqueezySecret = "test-lemonsqueezy-secret";
    public const string AdminKey = "test-admin-key";

    public RecordingNotifier Notifier { get; } = new();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Webhooks:Stripe:SigningSecret", StripeSecret);
        builder.UseSetting("Webhooks:LemonSqueezy:SigningSecret", LemonSqueezySecret);
        builder.UseSetting("Admin:ApiKey", AdminKey);
        builder.UseSetting("Demo:WritesPerMinute", "1000");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<LedgerDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<LedgerDbContext>>();
            services.AddDbContext<LedgerDbContext>(options => options.UseSqlite(_connection));
            services.RemoveAll<IWebhookNotifier>();
            services.AddSingleton<IWebhookNotifier>(Notifier);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        if (_connection.State != System.Data.ConnectionState.Open)
        {
            _connection.Open();
        }

        var host = base.CreateHost(builder);

        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.EnsureCreated();

        return host;
    }

    public async Task<int> CountAsync(string providerEventId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
        return await db.ReceivedWebhooks.CountAsync(w => w.ProviderEventId == providerEventId);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
