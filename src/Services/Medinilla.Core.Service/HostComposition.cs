using Medinilla.Adapters.Grpc;
using Medinilla.Core;
using Medinilla.Core.Ocpp16;
using Medinilla.Core.Ocpp201;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Globalization;

namespace Medinilla.Services.Core;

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
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Redis:Uri"] ?? o.Uri;
            o.WorkQueue = configuration["RequestQueue"] ?? o.WorkQueue;
            if (TimeSpan.TryParse(
                    configuration["Redis:CredentialTtl"],
                    CultureInfo.InvariantCulture,
                    out var credentialTtl))
            {
                o.CredentialTtl = credentialTtl;
            }
            o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
            o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
        }).ForCore().ForEventPublisher();
        services.AddGrpcAdapter();
        services.AddRedisWorkQueueWorker();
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
