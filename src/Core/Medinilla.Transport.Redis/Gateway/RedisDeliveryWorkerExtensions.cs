using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis.Gateway;

public static class RedisDeliveryWorkerExtensions
{
    public static IServiceCollection AddRedisDeliveryWorker(this IServiceCollection services) =>
        services.AddHostedService<RedisDeliveryWorker>();
}
