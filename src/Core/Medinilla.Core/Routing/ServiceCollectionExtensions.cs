using Medinilla.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Routing;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOcppProtocol(this IServiceCollection services, OcppProtocolProfile profile)
    {
        services.AddKeyedSingleton<OcppProtocolProfile>(profile.Name, profile);
        services.AddSingleton(new OcppProtocolRegistration(profile));
        services.AddKeyedScoped<IOcppCallRouter, OcppCallRouter>(profile.Name);
        services.AddKeyedScoped<IOcppActionsFactory, OcppActionsFactory>(profile.Name);
        services.AddKeyedScoped<IOcppChargerCommandFactory, OcppChargerCommandsFactory>(profile.Name);

        return services;
    }
}
