using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Services.Core;
using Medinilla.Services.Tests.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Tests;

public class CoreCompositionShould
{
    private static IConfiguration Config(string redisUri = "localhost:6379") =>
        CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Server=127.0.0.1;Port=5432;Database=medinilla;User Id=medinilla;Password=medinilla;"),
            ("Redis:Uri", redisUri),
            ("RequestQueue", "medinilla.core.request"),
            ("Webhooks:EventsStream", "medinilla:{webhooks}:events"),
            ("Webhooks:PayloadField", "payload"));

    [Fact]
    public void RegisterEveryPortExactlyOnceAndOnlyTheCoreWorker()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config());

        using var provider = services.BuildProvider();

        services.AssertSingleKeyed<IOcppCallRouter>(OcppProtocols.Ocpp201);
        services.AssertSingleKeyed<IOcppCallRouter>(OcppProtocols.Ocpp16);
        services.AssertNoUnkeyed<IOcppCallRouter>();
        services.AssertSingle<IChargerTransport>();
        services.AssertSingle<IChargerRouteTable>();
        services.AssertSingle<BaseOcppRoutingTable>();
        services.AssertSingle<IChargerEventPublisher>();
        services.AssertHostedServices("RedisWorkQueueWorker");
        Assert.DoesNotContain(services, d =>
            d.ServiceType.FullName?.StartsWith("Medinilla.Sequencing.", StringComparison.Ordinal) == true ||
            d.ImplementationType?.FullName?.StartsWith("Medinilla.Sequencing.", StringComparison.Ordinal) == true);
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

        scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);
        scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp16);
        scope.ServiceProvider.GetRequiredService<IChargerTransport>();
        scope.ServiceProvider.GetRequiredService<IChargerRouteTable>();
        scope.ServiceProvider.GetRequiredService<BaseOcppRoutingTable>();
        scope.ServiceProvider.GetRequiredService<IChargerEventPublisher>();
    }
}
