using Google.Protobuf;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.RealTime;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.Logging;
using CommsMessage = Medinilla.Transport.Redis.Comms.Comms;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class RedisChargerIngress(
    IMessagePublisher publisher,
    IInstanceIdentifier instance,
    IChargerRouteTable routeTable,
    GatewayRouteKeeper routeKeeper,
    RedisTransportOptions options,
    ILogger<RedisChargerIngress> logger) : IChargerIngress
{
    public async Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        var route = new ChargerRoute(instance.RoutingKey, session.ConnectionId, session.Protocol);
        await routeTable.RegisterAsync(session.ChargerId, route, ct);
        routeKeeper.Track(session.ChargerId, route);
    }

    public Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
        => PublishCommsAsync(session, CommsMessageType.OcppFrame, frame, ct);

    public async Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        var route = new ChargerRoute(instance.RoutingKey, session.ConnectionId, session.Protocol);
        routeKeeper.Untrack(session.ChargerId, route);
        try
        {
            await routeTable.UnregisterAsync(session.ChargerId, route, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Core still has to hear about the disconnect; the stale route expires on its own.
            logger.LogError(ex, "[{ClientId}] Could not remove route for connection {ConnectionId}", session.ChargerId, session.ConnectionId);
        }

        await PublishCommsAsync(session, CommsMessageType.ClientDisconnect, null, ct);
    }

    private async Task PublishCommsAsync(
        ChargerSession session,
        CommsMessageType type,
        byte[]? payload,
        CancellationToken ct)
    {
        var envelope = new QueuedMessageRequest
        {
            ClientIdentifier = session.ChargerId,
            RoutingKey = instance.RoutingKey,
            Payload = new CommsMessage
            {
                MessageType = type,
                ClientIdentifier = session.ChargerId,
                Payload = payload is null ? ByteString.Empty : ByteString.CopyFrom(payload),
                ConnectionIdentifier = session.ConnectionId,
                Protocol = session.Protocol,
            },
        };

        await publisher.PublishAsync(options.WorkQueue, envelope.ToByteArray(), ct);

        logger.LogInformation(
            "[{ClientId}] Comms: Sent {Type} to {Channel}",
            session.ChargerId,
            Enum.GetName(type),
            options.WorkQueue);
    }
}
