using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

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

        var ingressIndex = FindDescriptorIndex(services, typeof(IChargerIngress));
        if (ingressIndex < 0)
        {
            throw new InvalidOperationException(
                $"Cannot add OCPP-J sequencing: {typeof(IChargerIngress).FullName} is not registered.");
        }

        var connectionsIndex = FindDescriptorIndex(services, typeof(IChargerConnections));
        if (connectionsIndex < 0)
        {
            throw new InvalidOperationException(
                $"Cannot add OCPP-J sequencing: {typeof(IChargerConnections).FullName} is not registered.");
        }

        var ingressDescriptor = services[ingressIndex];
        var connectionsDescriptor = services[connectionsIndex];

        services.AddSingleton(sp =>
        {
            var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
            var options = sp.GetRequiredService<IOptions<OcppJSequencingOptions>>().Value;
            var timeProvider = sp.GetRequiredService<TimeProvider>();
            var logger = sp.GetService<ILogger<ConnectionSequencer>>()
                ?? NullLogger<ConnectionSequencer>.Instance;

            return new ConnectionSequencer(
                sp,
                scopeFactory,
                ingressDescriptor,
                connectionsDescriptor,
                options,
                timeProvider,
                logger);
        });

        services.AddHostedService<SequencingTimeoutSweeper>();

        services[ingressIndex] = new ServiceDescriptor(
            typeof(IChargerIngress),
            sp => new SequencingChargerIngress(sp.GetRequiredService<ConnectionSequencer>()),
            ingressDescriptor.Lifetime);

        services[connectionsIndex] = new ServiceDescriptor(
            typeof(IChargerConnections),
            sp => new SequencingChargerConnections(sp.GetRequiredService<ConnectionSequencer>()),
            connectionsDescriptor.Lifetime);

        return services;
    }

    private static int FindDescriptorIndex(IServiceCollection services, Type serviceType)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            if (services[i].ServiceType == serviceType)
            {
                return i;
            }
        }

        return -1;
    }
}
