using Medinilla.Adapters.Grpc;
using Medinilla.Core.Ocpp201;
using Medinilla.Core.Ocpp201.Workers;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Services.Core;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        services.AddOcpp201(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Redis:Uri"] ?? o.Uri;
            o.IngressChannel = configuration["RequestQueue"] ?? o.IngressChannel;
            o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
            o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
        }).ForCore().ForEventPublisher();
        services.AddGrpcAdapter();
        services.AddRedisIngressWorker();
        services.AddOcppCallTimeoutSweeperWorker();
    }
}
