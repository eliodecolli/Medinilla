using Medinilla.Adapters.Grpc;
using Medinilla.Core.Ocpp201;
using Medinilla.Core.Ocpp201.Workers;
using Medinilla.Gateway;
using Medinilla.Transport.InProcess;
using Medinilla.Transport.Webhooks;
using Medinilla.Transport.Webhooks.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Services.Monolith;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        services.AddOcpp201(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
        services.AddOcppWebsocketGateway();
        services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
        services.AddGrpcAdapter();
        services.AddInProcessTransport();
        services.AddInProcessReadyWorker();
        services.AddOcppCallTimeoutSweeperWorker();
        services.AddWebhookDeliveryWorker();
    }
}
