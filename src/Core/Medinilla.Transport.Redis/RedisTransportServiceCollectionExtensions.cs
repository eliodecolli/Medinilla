using Medinilla.Transport.Redis.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis;

public static class RedisTransportServiceCollectionExtensions
{
    public static RedisTransportBuilder AddRedisTransport(
        this IServiceCollection services,
        Action<RedisTransportOptions>? configure = null)
    {
        var options = new RedisTransportOptions();
        configure?.Invoke(options);

        if (!services.Any(d => d.ServiceType == typeof(RedisTransportOptions)))
        {
            services.AddSingleton(options);
        }

        if (!services.Any(d => d.ServiceType == typeof(IMessagePublisher)))
        {
            services.AddRedisMessaging(options);
        }

        return new RedisTransportBuilder(services, options);
    }
}
