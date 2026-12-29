using Medinilla.Adapters.Grpc;
using Medinilla.Core;
using Medinilla.Core.Ocpp16;
using Medinilla.Core.Ocpp201;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Core;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMedinillaCore(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
        services.AddOcpp201();
        services.AddOcpp16();
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Redis:Uri"] ?? o.Uri;
            o.WorkQueue = configuration["RequestQueue"] ?? o.WorkQueue;
            o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
            o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
        }).ForCore().ForEventPublisher();
        services.AddGrpcAdapter();
        services.AddRedisWorkQueueWorker();
    }
}
