using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Debugging;
using Serilog.Sinks.Grafana.Loki;

namespace Medinilla.Logging;

public static class LoggingServiceCollectionExtensions
{
    public static IServiceCollection AddMedinillaLogging(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        string appName)
    {
        services.AddSerilog((_, loggerConfiguration) =>
        {
            loggerConfiguration.ReadFrom.Configuration(configuration);

            var lokiUri = configuration["Loki:Uri"];
            if (string.IsNullOrWhiteSpace(lokiUri))
            {
                return;
            }

            SelfLog.Enable(Console.Error);
            var tenant = configuration["Loki:Tenant"];
            loggerConfiguration.WriteTo.GrafanaLoki(
                lokiUri,
                labels:
                [
                    new LokiLabel { Key = "app", Value = appName },
                    new LokiLabel { Key = "env", Value = environment.EnvironmentName.ToLowerInvariant() },
                ],
                tenant: string.IsNullOrWhiteSpace(tenant) ? null : tenant);
        });

        return services;
    }
}
