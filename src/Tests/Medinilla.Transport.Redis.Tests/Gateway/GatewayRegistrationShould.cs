using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Gateway;
using Medinilla.Transport.Redis.Tests.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class GatewayRegistrationShould
{
    [Fact]
    public async Task ResolveEveryGatewayRedisBackedService()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri)) return;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IChargerConnections>(Mock.Of<IChargerConnections>());
        services.AddRedisTransport(o => o.Uri = redisUri).ForGateway();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var resolved = scope.ServiceProvider;

        Assert.IsType<RedisChargerRouteTable>(resolved.GetRequiredService<IChargerRouteTable>());
        Assert.NotNull(resolved.GetRequiredService<GatewayRouteKeeper>());
        Assert.IsType<RedisChargerIngress>(resolved.GetRequiredService<IChargerIngress>());
        Assert.IsType<InstanceIdentifier>(resolved.GetRequiredService<IInstanceIdentifier>());
        Assert.NotNull(resolved.GetRequiredService<RedisDeliveryReader>());
        Assert.IsType<RedisChargerCredentialSource>(resolved.GetRequiredService<IChargerCredentialSource>());
        Assert.NotNull(resolved.GetRequiredService<CredentialRequestTracker>());
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is GatewayRouteKeeper);
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is RedisCredentialDisconnectSubscriber);
    }

    [Fact]
    public void AddRedisDeliveryWorkerRegistersTheKeeperTheSubscriberAndTheDeliveryWorker()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisTransport().ForGateway();
        services.AddRedisDeliveryWorker();

        Assert.Equal(3, services.Count(d => d.ServiceType == typeof(IHostedService)));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(IHostedService) &&
            d.ImplementationType == typeof(RedisDeliveryWorker));
        Assert.Contains(services, d => d.ServiceType == typeof(RedisCredentialDisconnectSubscriber));
        var credentialSource = Assert.Single(services, d => d.ServiceType == typeof(IChargerCredentialSource));
        Assert.Equal(typeof(RedisChargerCredentialSource), credentialSource.ImplementationType);
    }
}
