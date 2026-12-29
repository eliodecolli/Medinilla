using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Gateway;

public static class GatewayServiceCollectionExtensions
{
    public static IServiceCollection AddOcppWebSocketGateway(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        var options = new GatewayOptions();
        var section = configuration.GetSection(GatewayOptions.SectionName);
        if (section.GetSection(nameof(GatewayOptions.Protocols)).Exists())
        {
            // Binding appends to the default list, so a configured list could never remove a protocol.
            options.Protocols.Clear();
        }
        section.Bind(options);
        var environmentName = environment?.EnvironmentName
            ?? configuration["ASPNETCORE_ENVIRONMENT"]
            ?? configuration["DOTNET_ENVIRONMENT"]
            ?? Environments.Production;
        if (!string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase)
            && (options.AllowAnonymous || options.AllowInsecureTransport))
        {
            throw new InvalidOperationException(
                "Gateway:AllowAnonymous and Gateway:AllowInsecureTransport are allowed only in the Development environment.");
        }

        return services.AddOcppWebSocketGateway(options);
    }

    public static IServiceCollection AddOcppWebSocketGateway(
        this IServiceCollection services,
        Action<GatewayOptions>? configure = null)
    {
        var options = new GatewayOptions();
        configure?.Invoke(options);
        return services.AddOcppWebSocketGateway(options);
    }

    private static IServiceCollection AddOcppWebSocketGateway(
        this IServiceCollection services,
        GatewayOptions options)
    {
        services.AddSingleton(options);
        services.TryAddSingleton<ConnectionRegistry>();
        services.TryAddSingleton<IChargerConnections>(sp => sp.GetRequiredService<ConnectionRegistry>());
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<IChargerCredentialSource, UnavailableChargerCredentialSource>();
        services.TryAddScoped<IChargerCredentialLoginReporter, NoOpChargerCredentialLoginReporter>();
        services.TryAddSingleton<IChargerAuthenticator>(sp =>
        {
            var gatewayOptions = sp.GetRequiredService<GatewayOptions>();
            return gatewayOptions.AllowAnonymous
                ? new AllowAllChargerAuthenticator()
                : new BasicChargerAuthenticator(
                    gatewayOptions,
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<BasicChargerAuthenticator>>());
        });
        services.AddTransient<ChargerSocket>();

        return services;
    }
}
