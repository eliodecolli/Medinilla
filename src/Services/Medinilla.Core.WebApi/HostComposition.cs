using Medinilla.Gateway;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Services.Gateway;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        services.AddOcppWebsocketGateway();
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Redis:Uri"] ?? o.Uri;
            o.IngressChannel = configuration["Comms:RequestQueue"] ?? o.IngressChannel;
        }).ForGateway();
        services.AddRedisDeliveryWorker();
    }
}
