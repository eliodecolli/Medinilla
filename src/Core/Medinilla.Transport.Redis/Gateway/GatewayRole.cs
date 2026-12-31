using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Credentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Gateway;

internal static class GatewayRole
{
    internal static void Register(IServiceCollection services, RedisTransportOptions options)
    {
        var producerMux = RedisUtils.ProducerConnectionMultiplexer;

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<IChargerRouteTable>(sp => new Core.RedisChargerRouteTable(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux)));
        services.AddSingleton<GatewayRouteKeeper>();
        services.AddHostedService(sp => sp.GetRequiredService<GatewayRouteKeeper>());
        services.AddSingleton<IInstanceIdentifier, InstanceIdentifier>();
        services.AddScoped<IChargerIngress, RedisChargerIngress>();
        services.AddScoped<RedisDeliveryReader>();

        services.TryAddSingleton<IChargerCredentialCacheReader>(sp => new RedisChargerCredentialCache(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux),
            sp.GetRequiredService<RedisTransportOptions>()));
        services.TryAddSingleton<CredentialRequestTracker>();
        services.Replace(ServiceDescriptor.Scoped<IChargerCredentialSource, RedisChargerCredentialSource>());
        services.Replace(ServiceDescriptor.Scoped<IChargerCredentialLoginReporter, RedisChargerCredentialLoginReporter>());
        services.AddSingleton(sp => new RedisCredentialDisconnectSubscriber(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.SubscriptionConnectionMultiplexer).GetSubscriber(),
            sp.GetRequiredService<IChargerConnections>(),
            sp.GetRequiredService<ILogger<RedisCredentialDisconnectSubscriber>>()));
        services.AddHostedService(sp => sp.GetRequiredService<RedisCredentialDisconnectSubscriber>());
    }
}
