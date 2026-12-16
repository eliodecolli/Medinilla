using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.InProcess;

internal sealed class InProcessChargerIngress(IServiceProvider serviceProvider) : IChargerIngress
{
    public async Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        using var scope = serviceProvider.CreateScope();
        var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(session.Protocol);
        await router.HandleConnectAsync(
            session.ChargerId,
            new ChargerConnection(InProcessTransport.RoutingKey, session.ConnectionId, session.ConnectedAtUnixMs),
            ct);
    }

    public async Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
    {
        using var scope = serviceProvider.CreateScope();
        var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(session.Protocol);
        await router.HandleFrameAsync(
            new IngressFrame(
                session.ChargerId,
                session.ConnectionId,
                InProcessTransport.RoutingKey,
                session.ConnectedAtUnixMs,
                frame),
            ct);
    }

    public async Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        using var scope = serviceProvider.CreateScope();
        var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(session.Protocol);
        await router.HandleDisconnectAsync(session.ChargerId, session.ConnectionId, ct);
    }
}
