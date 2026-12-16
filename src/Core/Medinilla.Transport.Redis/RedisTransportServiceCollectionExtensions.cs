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
        return new RedisTransportBuilder(services, options);
    }
}
