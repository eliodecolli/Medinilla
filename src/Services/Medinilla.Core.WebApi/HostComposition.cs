using Medinilla.Gateway;
using Medinilla.Sequencing;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Gateway;

namespace Medinilla.Services.Gateway;

public static class HostComposition
{
    public static void Configure(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        services.AddOcppWebSocketGateway(configuration, environment);
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Redis:Uri"] ?? o.Uri;
            o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
        }).ForGateway();
        services.AddRedisDeliveryWorker();
        services.AddOcppJSequencing();
    }
}
