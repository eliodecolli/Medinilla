using Medinilla.RealTime;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.WebApi;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddWebApiRedisBackend(this IServiceCollection services)
    {
        services.AddRedisMessaging();
        services.AddRedisDeliverySubscription();
        return services;
    }
}
