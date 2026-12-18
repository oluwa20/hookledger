using HookLedger.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.Azurite;
using Testcontainers.MsSql;

namespace HookLedger.ContainerTests;

/// <summary>
/// Real SQL Server and Azurite in Docker, with the API pointed at them. The database is built by
/// the real EF migrations, so these tests also prove the migrations run. Needs Docker running.
/// </summary>
public sealed class ContainersFixture : IAsyncLifetime
{
    // Test-only values. Real secrets come from user-secrets, .env or Key Vault.
    public const string StripeSecret = "container-test-stripe-secret";
    public const string AdminKey = "container-test-admin-key";

    private readonly MsSqlContainer _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    private readonly AzuriteContainer _azurite = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:latest")
        .WithInMemoryPersistence()
        .WithCommand("--skipApiVersionCheck")
        .Build();

    public WebApplicationFactory<Program> Api { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sql.StartAsync(), _azurite.StartAsync());

        Api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Ledger", _sql.GetConnectionString().Replace("Database=master", "Database=HookLedger", StringComparison.OrdinalIgnoreCase));
            builder.UseSetting("ConnectionStrings:Queue", _azurite.GetConnectionString());
            builder.UseSetting("Ledger:MigrateOnStartup", "true");
            builder.UseSetting("Ledger:PendingGrace", "00:00:00");
            builder.UseSetting("Ledger:ParkBaseDelay", "00:00:00");
            // With no park delay, a wake-up message would retry at once; these tests drive the sweep instead.
            builder.UseSetting("Ledger:RequeueParked", "false");
            builder.UseSetting("Webhooks:Stripe:SigningSecret", StripeSecret);
            builder.UseSetting("Admin:ApiKey", AdminKey);
        });

        // Starting the server runs the migrations.
        Api.CreateClient().Dispose();
        await Api.Services.GetRequiredService<WebhookQueueConsumer>().EnsureQueueAsync(CancellationToken.None);
    }

    public async Task<T> QueryAsync<T>(Func<LedgerDbContext, Task<T>> query)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<LedgerDbContext>());
    }

    /// <summary>Does what the worker does, until the queue is empty.</summary>
    public async Task DrainQueueAsync(CancellationToken cancellationToken)
    {
        var consumer = Api.Services.GetRequiredService<WebhookQueueConsumer>();
        while (await consumer.ReceiveOnceAsync(cancellationToken) > 0)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Api is not null)
        {
            await Api.DisposeAsync();
        }

        await _sql.DisposeAsync();
        await _azurite.DisposeAsync();
    }
}
