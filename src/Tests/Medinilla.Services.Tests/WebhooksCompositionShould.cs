using Medinilla.Core.Abstractions.Events;
using Medinilla.Services.Tests.Integration;
using Medinilla.Services.Webhooks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Tests;

public class WebhooksCompositionShould
{
    private static IConfiguration Config(string redisUri = "localhost:6379") =>
        CompositionTestHelpers.Configuration(
            ("Webhooks:RedisUri", redisUri),
            ("Webhooks:EventsStream", "medinilla:{webhooks}:events"),
            ("Webhooks:PayloadField", "payload"),
            ("Webhooks:ConsumerGroup", "medinilla.webhooks"),
            ("Webhooks:ConsumerName", "webhook-worker-1"),
            ("Webhooks:ReadBatchSize", "10"),
            ("Webhooks:IdleReadDelayMilliseconds", "500"),
            ("Webhooks:ErrorBackoffSeconds", "5"),
            ("Webhooks:MaxConcurrency", "8"),
            ("Webhooks:HttpTimeoutSeconds", "10"));

    [Fact]
    public void RegisterEveryPortExactlyOnceAndOnlyTheDeliveryWorker()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config());

        using var provider = services.BuildProvider();

        services.AssertSingle<IChargerEventFeed>();
        services.AssertHostedServices("WebhookDeliveryWorker");
    }

    [Fact]
    public void ResolveEveryPortWhenRedisIsAvailable()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri))
        {
            return;
        }

        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config(redisUri));

        using var provider = services.BuildProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IChargerEventFeed>();
    }
}
