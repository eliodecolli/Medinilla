using Medinilla.Adapters.Grpc;
using Medinilla.Core;
using Medinilla.Core.Ocpp16;
using Medinilla.Core.Ocpp201;
using Medinilla.Gateway;
using Medinilla.Sequencing;
using Medinilla.Transport.InProcess;
using Medinilla.Transport.Webhooks;
using Medinilla.Transport.Webhooks.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Monolith;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMedinillaCore(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
        services.AddOcpp201();
        services.AddOcpp16();
        services.AddOcppWebSocketGateway();
        services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
        services.AddGrpcAdapter();
        services.AddInProcessTransport();
        services.AddWebhookDeliveryWorker();
        services.AddOcppJSequencing();
    }
}
