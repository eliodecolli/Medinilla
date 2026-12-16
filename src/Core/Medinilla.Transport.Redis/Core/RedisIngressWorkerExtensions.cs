using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis.Core;

public static class RedisIngressWorkerExtensions
{
    public static IServiceCollection AddRedisIngressWorker(this IServiceCollection services) =>
        services.AddHostedService<RedisIngressWorker>();
}
