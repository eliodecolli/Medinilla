using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Credentials;
using Medinilla.Transport.Redis.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Core;

public class ServiceRegistrationShould
{
    [Fact]
    public async Task ResolveEveryCoreRedisBackedService()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri)) return;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IChargerCredentialSource>());
        services.AddRedisTransport(o => o.Uri = redisUri)
            .ForCore()
            .ForEventPublisher()
            .ForEventConsumer();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var resolved = scope.ServiceProvider;

        Assert.NotNull(resolved.GetRequiredService<IMessagePublisher>());
        Assert.NotNull(resolved.GetRequiredService<IReceiver>());
        Assert.NotNull(resolved.GetRequiredService<ICoreMessageSource>());
        Assert.IsType<RedisChargerRouteTable>(resolved.GetRequiredService<IChargerRouteTable>());
        Assert.IsType<RedisRoutingTable>(resolved.GetRequiredService<BaseOcppRoutingTable>());
        Assert.IsType<ChargerTransport>(resolved.GetRequiredService<IChargerTransport>());
        Assert.IsType<RedisChargerEventPublisher>(resolved.GetRequiredService<IChargerEventPublisher>());
        Assert.IsType<RedisChargerEventFeed>(resolved.GetRequiredService<IChargerEventFeed>());
        Assert.IsType<CoreMessageDispatcher>(resolved.GetRequiredService<CoreMessageDispatcher>());
        Assert.NotNull(resolved.GetRequiredService<IChargerCredentialCacheWriter>());
        Assert.IsType<RedisChargerCredentialNotifier>(resolved.GetRequiredService<IChargerCredentialNotifier>());
        Assert.NotNull(resolved.GetRequiredService<RedisCredentialRequestHandler>());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddRedisWorkQueueWorkerRegistersExactlyOneHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisTransport()
            .ForCore()
            .ForEventPublisher()
            .ForEventConsumer();
        services.AddRedisWorkQueueWorker();

        var hosted = Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
        Assert.Equal(typeof(RedisWorkQueueWorker), hosted.ImplementationType);
    }
}
