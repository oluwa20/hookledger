using Azure.Core;
using Azure.Identity;
using Azure.Storage.Queues;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HookLedger.Data;

public static class LedgerServiceCollectionExtensions
{
    public static IServiceCollection AddLedger(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<LedgerOptions>(configuration.GetSection(LedgerOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton(_ => CreateDataSource(configuration));
        services.AddDbContext<LedgerDbContext>((sp, options) =>
            options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), npgsql => npgsql.EnableRetryOnFailure()));
        services.AddScoped<WebhookLedger>();
        services.AddScoped<LedgerProcessor>();

        services.AddSingleton(sp => CreateQueueClient(
            configuration,
            sp.GetRequiredService<IOptions<LedgerOptions>>().Value.QueueName));
        services.AddSingleton<IWebhookNotifier, StorageQueueNotifier>();
        services.AddSingleton<WebhookQueueConsumer>();

        return services;
    }

    /// <summary>
    /// "ConnectionStrings:Queue" is either a full connection string (Azurite, local runs) or just the
    /// queue service address, such as https://account.queue.core.windows.net. With an address, the app
    /// signs in with its managed identity in Azure, or your own az login locally, and holds no key.
    /// </summary>
    public static QueueClient CreateQueueClient(IConfiguration configuration, string queueName)
    {
        // Base64 messages are what Azure Functions and KEDA's queue scaler expect.
        var options = new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 };
        var setting = configuration.GetConnectionString("Queue");

        if (Uri.TryCreate(setting, UriKind.Absolute, out var serviceUri) && serviceUri.Scheme == Uri.UriSchemeHttps)
        {
            var queueUri = new Uri(serviceUri, queueName);
            return new QueueClient(queueUri, CreateCredential(configuration), options);
        }

        return new QueueClient(setting, queueName, options);
    }

    /// <summary>
    /// "ConnectionStrings:Ledger" is a normal PostgreSQL connection string. With "Ledger:EntraAuth" set,
    /// as in Azure, it carries no password: the app signs in with a Microsoft Entra token for its managed
    /// identity, fetched before the old one runs out.
    /// </summary>
    public static NpgsqlDataSource CreateDataSource(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var builder = new NpgsqlDataSourceBuilder(configuration.GetConnectionString("Ledger"));
        if (configuration.GetValue<bool>("Ledger:EntraAuth"))
        {
            var credential = CreateCredential(configuration);
            var scope = new TokenRequestContext(["https://ossrdbms-aad.database.windows.net/.default"]);
            builder.UsePeriodicPasswordProvider(
                async (_, cancellationToken) =>
                    (await credential.GetTokenAsync(scope, cancellationToken).ConfigureAwait(false)).Token,
                successRefreshInterval: TimeSpan.FromMinutes(50),
                failureRefreshInterval: TimeSpan.FromSeconds(10));
        }

        return builder.Build();
    }

    private static TokenCredential CreateCredential(IConfiguration configuration)
    {
        // Container Apps sets AZURE_CLIENT_ID to the user-assigned identity the app runs as.
        var clientId = configuration["AZURE_CLIENT_ID"];
        return string.IsNullOrEmpty(clientId)
            ? new DefaultAzureCredential()
            : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
    }
}
