using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Events;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Types;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Abstractions.Events;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Sequencing;

internal static class SequencingServiceCollectionExtensions
{
    public static IServiceCollection AddCoreRedisBackend(this IServiceCollection services)
    {
        services.AddRedisMessaging();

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
        services.AddScoped<IChargerEventPublisher, RedisChargerEventPublisher>();

        return services;
    }
}
