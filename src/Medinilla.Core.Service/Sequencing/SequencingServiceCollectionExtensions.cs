using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Sequencing;

internal static class SequencingServiceCollectionExtensions
{
    public static IServiceCollection AddOcppRedisSequencing(this IServiceCollection services)
    {
        services.AddSingleton<IOcppCallSequencer>(sp => new RedisOcppCallSequencer(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer)));

        return services;
    }
}
