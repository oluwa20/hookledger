using HookLedger.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.Azurite;
using Testcontainers.PostgreSql;

namespace HookLedger.ContainerTests;

/// <summary>
/// Real PostgreSQL and Azurite in Docker, with the API pointed at them. The database is built by
/// the real EF migrations, so these tests also prove the migrations run. Needs Docker running,
/// unless HOOKLEDGER_TEST_POSTGRES and HOOKLEDGER_TEST_QUEUE point at a PostgreSQL database and a
/// queue endpoint you already run (the database is dropped and rebuilt).
/// </summary>
public sealed class ContainersFixture : IAsyncLifetime
{
    // Test-only values. Real secrets come from user-secrets, .env or Key Vault.
    public const string StripeSecret = "container-test-stripe-secret";
    public const string AdminKey = "container-test-admin-key";

    private PostgreSqlContainer? _sql;

    private AzuriteContainer? _azurite;

    public WebApplicationFactory<Program> Api { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var ledger = Environment.GetEnvironmentVariable("HOOKLEDGER_TEST_POSTGRES");
        var queue = Environment.GetEnvironmentVariable("HOOKLEDGER_TEST_QUEUE");
        if (string.IsNullOrEmpty(ledger) || string.IsNullOrEmpty(queue))
        {
            _sql = new PostgreSqlBuilder("postgres:17-alpine").WithDatabase("hookledger").Build();
            _azurite = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:latest")
                .WithInMemoryPersistence()
                .WithCommand("--skipApiVersionCheck")
                .Build();
            await Task.WhenAll(_sql.StartAsync(), _azurite.StartAsync());
            ledger = _sql.GetConnectionString();
            queue = _azurite.GetConnectionString();
        }
        else
        {
            await DropDatabaseAsync(ledger!);
        }

        Api = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Ledger", ledger);
            builder.UseSetting("ConnectionStrings:Queue", queue);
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

    // Starts the outside database from empty, as a fresh container would be.
    private static async Task DropDatabaseAsync(string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var admin = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{target.Database}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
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

        if (_sql is not null)
        {
            await _sql.DisposeAsync();
        }

        if (_azurite is not null)
        {
            await _azurite.DisposeAsync();
        }
    }
}
