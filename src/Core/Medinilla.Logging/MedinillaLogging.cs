using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Medinilla.Logging;

public static class MedinillaLogging
{
    private const string LokiLabels = "Serilog:WriteTo:Loki:Args:labels";

    public static IConfiguration WithLoggingDefaults(
        IConfiguration configuration,
        IHostEnvironment environment,
        string appName)
    {
        using var defaults = typeof(MedinillaLogging).Assembly
            .GetManifestResourceStream("logging.json")!;

        return new ConfigurationBuilder()
            .AddJsonStream(defaults)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{LokiLabels}:0:Value"] = appName,
                [$"{LokiLabels}:1:Value"] = environment.EnvironmentName.ToLowerInvariant(),
            })
            .AddConfiguration(configuration)
            .Build();
    }

    public static IServiceCollection AddMedinillaLogging(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        string appName)
    {
        var settings = WithLoggingDefaults(configuration, environment, appName);
        return services.AddSerilog((_, logger) => logger.ReadFrom.Configuration(settings));
    }
}
