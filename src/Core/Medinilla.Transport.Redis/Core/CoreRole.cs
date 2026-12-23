using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Core;

internal static class CoreRole
{
    internal static void Register(IServiceCollection services, RedisTransportOptions options)
    {
        var producerMux = RedisUtils.ProducerConnectionMultiplexer;

        services.AddSingleton<ICoreMessageSource>(sp =>
            ActivatorUtilities.CreateInstance<RedisCoreMessageSource>(sp));

        services.TryAddSingleton<IChargerRouteTable>(sp => new RedisChargerRouteTable(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux)));

        services.AddScoped<BaseOcppRoutingTable, RedisRoutingTable>();
        services.AddScoped<IChargerTransport, ChargerTransport>();
        services.AddSingleton<CoreMessageDispatcher>();
    }
}
