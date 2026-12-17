using Azure.Storage.Queues;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace HookLedger.Data;

public static class LedgerServiceCollectionExtensions
{
    public static IServiceCollection AddLedger(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<LedgerOptions>(configuration.GetSection(LedgerOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        services.AddDbContext<LedgerDbContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("Ledger"), sql => sql.EnableRetryOnFailure()));
        services.AddScoped<WebhookLedger>();
        services.AddScoped<LedgerProcessor>();

        // Base64 messages are what Azure Functions and KEDA's queue scaler expect.
        services.AddSingleton(sp => new QueueClient(
            configuration.GetConnectionString("Queue"),
            sp.GetRequiredService<IOptions<LedgerOptions>>().Value.QueueName,
            new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 }));
        services.AddSingleton<IWebhookNotifier, StorageQueueNotifier>();
        services.AddSingleton<WebhookQueueConsumer>();

        return services;
    }
}
