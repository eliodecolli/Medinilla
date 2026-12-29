using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Gateway;
using Medinilla.Services.Gateway;
using Medinilla.Services.Tests.Integration;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Services.Tests;

public class GatewayCompositionShould
{
    private static IConfiguration Config(string redisUri = "localhost:6379") =>
        CompositionTestHelpers.Configuration(
            ("Redis:Uri", redisUri),
            ("Comms:RequestQueue", "medinilla.core.request"),
            ("Ocpp:Sequencing:InboundQueueLimit", "3"),
            ("Ocpp:Sequencing:CallTimeout", "00:01:30"),
            ("Ocpp:Sequencing:SweepInterval", "00:00:05"));

    [Fact]
    public void RegisterEveryPortExactlyOnceAndTheDeliveryAndSequencingWorkers()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config());

        using var provider = services.BuildProvider();

        services.AssertSingle<IChargerIngress>();
        services.AssertSingle<IChargerConnections>();
        services.AssertSingle<IChargerRouteTable>();
        services.AssertSingle<IChargerAuthenticator>();
        services.AssertSingle<IChargerCredentialSource>();
        Assert.Equal(
            typeof(RedisChargerCredentialSource),
            Assert.Single(services, d => d.ServiceType == typeof(IChargerCredentialSource)).ImplementationType);
        Assert.Equal(
            typeof(RedisChargerCredentialLoginReporter),
            Assert.Single(services, d => d.ServiceType == typeof(IChargerCredentialLoginReporter)).ImplementationType);
        services.AssertSingle<IOcppMessageQueue>();
        Assert.Equal(3, services.Count(d => d.ServiceType == typeof(IHostedService)));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(IHostedService) &&
            d.ImplementationType == typeof(RedisDeliveryWorker));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(GatewayRouteKeeper) &&
            d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, d => d.ServiceType == typeof(RedisCredentialDisconnectSubscriber));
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

        CompositionTestHelpers.AssertSequencingRegistered(provider);
        scope.ServiceProvider.GetRequiredService<IChargerAuthenticator>();
        scope.ServiceProvider.GetRequiredService<IChargerRouteTable>();
        scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>();
        scope.ServiceProvider.GetRequiredService<GatewayRouteKeeper>();
    }
}
