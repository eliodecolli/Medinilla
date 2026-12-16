using Medinilla.Core.Abstractions.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis.Events;

internal static class EventPublisherRole
{
    internal static void Register(IServiceCollection services, RedisTransportOptions options)
    {
        services.AddScoped<IChargerEventPublisher, RedisChargerEventPublisher>();
    }
}
