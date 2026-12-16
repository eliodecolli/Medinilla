using Medinilla.Core.Abstractions.Events;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Transport.Webhooks.Tests;

public class WebhooksRegistrationShould
{
    [Fact]
    public void AddWebhooksRegistersNoHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddWebhooks(_ => { });

        using var provider = services.BuildServiceProvider();

        Assert.Empty(provider.GetServices<IHostedService>());
    }

    [Fact]
    public void AddWebhookDeliveryWorkerRegistersExactlyOneHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IChargerEventFeed>(new FakeFeed());
        services.AddWebhooks(_ => { });
        services.AddWebhookDeliveryWorker();

        using var provider = services.BuildServiceProvider();

        var hosted = Assert.Single(provider.GetServices<IHostedService>());
        Assert.IsType<WebhookDeliveryWorker>(hosted);
    }

    private sealed class FakeFeed : IChargerEventFeed
    {
        public Task<IReadOnlyList<FeedEntry>> ReadAsync(int max, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FeedEntry>>([]);

        public Task AcknowledgeAsync(string id, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
