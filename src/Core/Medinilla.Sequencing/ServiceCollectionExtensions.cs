using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Sequencing;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOcppJSequencing(
        this IServiceCollection services,
        Action<OcppJSequencingOptions>? configure = null)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        var optionsBuilder = services.AddOptions<OcppJSequencingOptions>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IConfiguration)))
        {
            optionsBuilder.BindConfiguration("Ocpp:Sequencing");
        }

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.AddTransient<IOcppMessageQueue, OcppJMessageQueue>();

        return services;
    }
}
