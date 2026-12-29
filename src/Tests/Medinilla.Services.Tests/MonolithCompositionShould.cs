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
            ("Ocpp:Sequencing:InboundQueueLimit", "3"),
            ("Ocpp:Sequencing:CallTimeout", "00:01:30"),
            ("Ocpp:Sequencing:SweepInterval", "00:00:05"),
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
        services.AssertSingle<IOcppMessageQueue>();
        services.AssertSingleKeyed<IOcppCallRouter>(OcppProtocols.Ocpp201);
        services.AssertSingleKeyed<IOcppCallRouter>(OcppProtocols.Ocpp16);
        services.AssertNoUnkeyed<IOcppCallRouter>();
        services.AssertSingle<IChargerTransport>();
        services.AssertSingle<IChargerRouteTable>();
        services.AssertSingle<BaseOcppRoutingTable>();
        services.AssertSingle<IChargerEventPublisher>();
        services.AssertSingle<IChargerEventFeed>();
        services.AssertHostedServices("WebhookDeliveryWorker");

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

        CompositionTestHelpers.AssertSequencingRegistered(provider);
        scope.ServiceProvider.GetRequiredService<IChargerAuthenticator>();
        scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);
        scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp16);
        scope.ServiceProvider.GetRequiredService<IChargerTransport>();
        scope.ServiceProvider.GetRequiredService<IChargerRouteTable>();
        scope.ServiceProvider.GetRequiredService<BaseOcppRoutingTable>();
        scope.ServiceProvider.GetRequiredService<IChargerEventPublisher>();
        scope.ServiceProvider.GetRequiredService<IChargerEventFeed>();
    }
}
