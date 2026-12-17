using Medinilla.Gateway;
using Medinilla.Sequencing;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Gateway;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOcppWebSocketGateway();
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Redis:Uri"] ?? o.Uri;
            o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
        }).ForGateway();
        services.AddRedisDeliveryWorker();
        services.AddOcppJSequencing();
    }
}
