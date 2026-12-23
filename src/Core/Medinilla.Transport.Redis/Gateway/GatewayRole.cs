using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    }
}
