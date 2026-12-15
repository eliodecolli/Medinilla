using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Types;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Sequencing;

internal static class SequencingServiceCollectionExtensions
{
    public static IServiceCollection AddOcppRedisBackend(this IServiceCollection services)
    {
        var producerMux = RedisUtils.ProducerConnectionMultiplexer;

        services.AddSingleton<ICallStateStore>(sp => new RedisCallStateStore(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux)));

        services.AddSingleton<IOutboundCallQueue>(sp => new RedisOutboundCallQueue(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(producerMux),
            sp.GetRequiredService<ILogger<RedisOutboundCallQueue>>()));

        services.AddSingleton<ICoreMessageSource>(sp => new RedisCoreMessageSource(
            sp.GetRequiredService<IReceiver>(),
            sp.GetRequiredService<CommunicationSettings>()));

        return services;
    }
}
