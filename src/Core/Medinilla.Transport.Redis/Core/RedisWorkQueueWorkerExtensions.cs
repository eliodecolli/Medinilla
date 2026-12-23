using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis.Core;

public static class RedisWorkQueueWorkerExtensions
{
    public static IServiceCollection AddRedisWorkQueueWorker(this IServiceCollection services) =>
        services.AddHostedService<RedisWorkQueueWorker>();
}
