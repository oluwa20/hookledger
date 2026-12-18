using HookLedger.Data;
using Microsoft.Extensions.Configuration;

namespace HookLedger.IntegrationTests;

/// <summary>The queue setting takes a connection string locally and a bare address in Azure.</summary>
public class QueueClientSetupTests
{
    private static IConfiguration Config(string queueSetting, string? clientId = null) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Queue"] = queueSetting,
                ["AZURE_CLIENT_ID"] = clientId,
            })
            .Build();

    [Fact]
    public void Service_address_points_the_client_at_that_account()
    {
        var client = LedgerServiceCollectionExtensions.CreateQueueClient(
            Config("https://hookledgerdev.queue.core.windows.net", clientId: "00000000-0000-0000-0000-000000000001"),
            "webhooks");

        Assert.Equal("hookledgerdev", client.AccountName);
        Assert.Equal("webhooks", client.Name);
        Assert.Equal(new Uri("https://hookledgerdev.queue.core.windows.net/webhooks"), client.Uri);
    }

    [Fact]
    public void Connection_string_still_works_for_azurite()
    {
        var client = LedgerServiceCollectionExtensions.CreateQueueClient(Config("UseDevelopmentStorage=true"), "webhooks");

        Assert.Equal("devstoreaccount1", client.AccountName);
        Assert.Equal("webhooks", client.Name);
    }
}
