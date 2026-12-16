using Medinilla.Core.Abstractions.Transport;
using Medinilla.Gateway;
using Medinilla.Services.Gateway;
using Medinilla.Services.Tests.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Tests;

public class GatewayCompositionShould
{
    private static IConfiguration Config(string redisUri = "localhost:6379") =>
        CompositionTestHelpers.Configuration(
            ("Redis:Uri", redisUri),
            ("Comms:RequestQueue", "medinilla.core.request"));

    [Fact]
    public void RegisterEveryPortExactlyOnceAndOnlyTheDeliveryWorker()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, Config());

        using var provider = services.BuildProvider();

        services.AssertSingle<IChargerIngress>();
        services.AssertSingle<IChargerConnections>();
        services.AssertSingle<IChargerAuthenticator>();
        services.AssertHostedServices("RedisDeliveryWorker");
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

        scope.ServiceProvider.GetRequiredService<IChargerIngress>();
        scope.ServiceProvider.GetRequiredService<IChargerConnections>();
        scope.ServiceProvider.GetRequiredService<IChargerAuthenticator>();
    }
}
