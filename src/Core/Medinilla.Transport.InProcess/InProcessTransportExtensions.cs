using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Transport.InProcess;

public static class InProcessTransportExtensions
{
    public static IServiceCollection AddInProcessTransport(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddSingleton<ICallStateStore, InMemoryCallStateStore>();
        services.AddSingleton<IChargerLocationStore, InMemoryChargerLocationStore>();
        services.AddSingleton<InMemoryRoutingTableStore>();
        services.AddSingleton(sp => new InMemoryRoutingTable(sp.GetRequiredService<InMemoryRoutingTableStore>()));
        services.AddSingleton<BaseOcppRoutingTable>(sp => sp.GetRequiredService<InMemoryRoutingTable>());

        services.AddSingleton<InMemoryOutboundCallQueue>();
        services.AddSingleton<IOutboundCallQueue>(sp => sp.GetRequiredService<InMemoryOutboundCallQueue>());
        services.AddSingleton(sp => new InProcessReadyReader(sp.GetRequiredService<InMemoryOutboundCallQueue>().ReadyReader));

        services.AddSingleton<IChargerIngress, InProcessChargerIngress>();
        services.AddSingleton<IChargerTransport, InProcessChargerTransport>();

        services.AddSingleton<InMemoryEventChannel>();
        services.AddSingleton<IChargerEventPublisher>(sp => sp.GetRequiredService<InMemoryEventChannel>());
        services.AddSingleton<IChargerEventFeed>(sp => sp.GetRequiredService<InMemoryEventChannel>());

        return services;
    }

    public static IServiceCollection AddInProcessReadyWorker(this IServiceCollection services)
        => services.AddHostedService<InProcessReadyWorker>();
}
