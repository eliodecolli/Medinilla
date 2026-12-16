using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis.Gateway;

internal static class GatewayRole
{
    internal static void Register(IServiceCollection services, RedisTransportOptions options)
    {
        services.AddSingleton<IInstanceIdentifier, InstanceIdentifier>();
        services.AddScoped<IChargerIngress, RedisChargerIngress>();
        services.AddScoped<RedisDeliveryReader>();
    }
}
