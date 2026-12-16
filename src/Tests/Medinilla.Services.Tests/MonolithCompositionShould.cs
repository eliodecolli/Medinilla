using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Gateway;
using Medinilla.Services.Monolith;
using Medinilla.Transport.Redis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Tests;

public class MonolithCompositionShould
{
    private static IConfiguration Config() =>
        CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Server=127.0.0.1;Port=5432;Database=medinilla;User Id=medinilla;Password=medinilla;"),
            ("Webhooks:ReadBatchSize", "10"),
            ("Webhooks:IdleReadDelayMilliseconds", "500"),
            ("Webhooks:ErrorBackoffSeconds", "5"),
            ("Webhooks:MaxConcurrency", "8"),
            ("Webhooks:HttpTimeoutSeconds", "10"));

    [Fact]
    public void RegisterEveryPortExactlyOnceAndOnlyTheMonolithWorkers()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config());

        using var provider = services.BuildProvider();

        services.AssertSingle<IChargerIngress>();
        services.AssertSingle<IChargerConnections>();
        services.AssertSingle<IChargerAuthenticator>();
        services.AssertSingleKeyed<IOcppCallRouter>(OcppProtocols.Ocpp201);
        services.AssertNoUnkeyed<IOcppCallRouter>();
        services.AssertSingle<IChargerTransport>();
        services.AssertSingle<ICallStateStore>();
        services.AssertSingle<IOutboundCallQueue>();
        services.AssertSingle<IChargerLocationStore>();
        services.AssertSingle<BaseOcppRoutingTable>();
        services.AssertSingle<IChargerEventPublisher>();
        services.AssertSingle<IChargerEventFeed>();
        services.AssertHostedServices(
            "InProcessReadyWorker",
            "OcppCallTimeoutSweeperWorker",
            "WebhookDeliveryWorker");

        var redisAssembly = typeof(RedisTransportOptions).Assembly;
        Assert.DoesNotContain(services, d =>
            d.ServiceType.Assembly == redisAssembly ||
            d.ImplementationType?.Assembly == redisAssembly);
    }

    [Fact]
    public void ResolveEveryPort()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config());

        using var provider = services.BuildProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IChargerIngress>();
        scope.ServiceProvider.GetRequiredService<IChargerConnections>();
        scope.ServiceProvider.GetRequiredService<IChargerAuthenticator>();
        scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);
        scope.ServiceProvider.GetRequiredService<IChargerTransport>();
        scope.ServiceProvider.GetRequiredService<ICallStateStore>();
        scope.ServiceProvider.GetRequiredService<IOutboundCallQueue>();
        scope.ServiceProvider.GetRequiredService<IChargerLocationStore>();
        scope.ServiceProvider.GetRequiredService<BaseOcppRoutingTable>();
        scope.ServiceProvider.GetRequiredService<IChargerEventPublisher>();
        scope.ServiceProvider.GetRequiredService<IChargerEventFeed>();
    }
}
