using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Core;

internal static class CoreRole
{
    internal static void Register(IServiceCollection services, RedisTransportOptions options)
    {
        var producerMux = RedisUtils.ProducerConnectionMultiplexer;

        services.AddSingleton<ICallStateStore>(sp => new RedisCallStateStore(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux)));

        services.AddSingleton<IOutboundCallQueue>(sp => new RedisOutboundCallQueue(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux),
            sp.GetRequiredService<ILogger<RedisOutboundCallQueue>>()));

        services.AddSingleton<ICoreMessageSource>(sp =>
            ActivatorUtilities.CreateInstance<RedisCoreMessageSource>(sp));

        services.AddSingleton<IChargerLocationStore>(sp => new RedisChargerLocationStore(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux)));

        services.AddScoped<BaseOcppRoutingTable, RedisRoutingTable>();
        services.AddScoped<IChargerTransport, ChargerTransport>();
        services.AddSingleton<CoreMessageDispatcher>();
    }
}
