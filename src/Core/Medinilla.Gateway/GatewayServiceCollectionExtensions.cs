using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Gateway;

public static class GatewayServiceCollectionExtensions
{
    public static IServiceCollection AddOcppWebSocketGateway(
        this IServiceCollection services,
        Action<GatewayOptions>? configure = null)
    {
        var options = new GatewayOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.AddSingleton<ConnectionRegistry>();
        services.AddSingleton<IChargerConnections>(sp => sp.GetRequiredService<ConnectionRegistry>());
        services.TryAddSingleton<IChargerAuthenticator, AllowAllChargerAuthenticator>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddTransient<ChargerSocket>();

        return services;
    }
}
