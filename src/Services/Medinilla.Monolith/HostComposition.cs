using Medinilla.Adapters.Grpc;
using Medinilla.Core;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Ocpp16;
using Medinilla.Core.Ocpp201;
using Medinilla.Gateway;
using Medinilla.Sequencing;
using Medinilla.Transport.InProcess;
using Medinilla.Transport.Webhooks;
using Medinilla.Transport.Webhooks.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Services.Monolith;

public static class HostComposition
{
    public static void Configure(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        var autoRegisterAccountName = ReadAutoRegisterAccountName(configuration, environment);
        services.AddMedinillaCore(o =>
        {
            o.ConnectionString = configuration.GetConnectionString("MedinillaCore");
            o.AutoRegisterAccountName = autoRegisterAccountName;
        });
        services.AddOcpp201();
        services.AddOcpp16();
        services.AddOcppWebSocketGateway(configuration, environment);
        services.Replace(ServiceDescriptor.Scoped<IChargerCredentialNotifier, GatewayChargerCredentialNotifier>());
        services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
        services.AddGrpcAdapter();
        services.AddInProcessTransport();
        services.AddWebhookDeliveryWorker();
        services.AddOcppJSequencing();
    }

    private static string? ReadAutoRegisterAccountName(
        IConfiguration configuration,
        IHostEnvironment? environment)
    {
        var accountName = configuration["Provisioning:AutoRegisterAccountName"];
        if (string.IsNullOrWhiteSpace(accountName))
        {
            return null;
        }

        var environmentName = environment?.EnvironmentName
            ?? configuration["ASPNETCORE_ENVIRONMENT"]
            ?? configuration["DOTNET_ENVIRONMENT"]
            ?? Environments.Production;
        if (!string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Provisioning:AutoRegisterAccountName is allowed only in the Development environment.");
        }

        return accountName;
    }
}
