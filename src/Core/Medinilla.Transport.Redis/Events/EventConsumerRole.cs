using Medinilla.Core.Abstractions.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis.Events;

internal static class EventConsumerRole
{
    internal static void Register(IServiceCollection services, RedisTransportOptions options)
    {
        services.AddSingleton<IChargerEventFeed, RedisChargerEventFeed>();
    }
}
