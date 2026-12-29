using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.InProcess;

internal sealed class InProcessChargerIngress(IServiceProvider serviceProvider) : IChargerIngress
{
    public Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
        => serviceProvider
            .GetRequiredService<IChargerRouteTable>()
            .RegisterAsync(
                session.ChargerId,
                new ChargerRoute(InProcessTransport.RoutingKey, session.ConnectionId, session.Protocol),
                ct);

    public async Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
    {
        using var scope = serviceProvider.CreateScope();
        var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(session.Protocol);
        await router.HandleFrameAsync(
            new IngressFrame(
                session.ChargerId,
                session.ConnectionId,
                InProcessTransport.RoutingKey,
                frame),
            ct);
    }

    public async Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        await serviceProvider
            .GetRequiredService<IChargerRouteTable>()
            .UnregisterAsync(
                session.ChargerId,
                new ChargerRoute(InProcessTransport.RoutingKey, session.ConnectionId, session.Protocol),
                ct);

        using var scope = serviceProvider.CreateScope();
        var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(session.Protocol);
        await router.HandleDisconnectAsync(session.ChargerId, session.ConnectionId, ct);
    }
}
