using Google.Protobuf;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Transport.Redis.Messaging;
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

    public async Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
    {
        var envelope = new QueuedMessageRequest
        {
            ClientIdentifier = session.ChargerId,
            RoutingKey = instance.RoutingKey,
            Payload = new CommsMessage
            {
                MessageType = CommsMessageType.OcppFrame,
                Payload = ByteString.CopyFrom(frame),
                ConnectionIdentifier = session.ConnectionId,
                Protocol = session.Protocol,
            },
        };

        await publisher.PublishAsync(options.WorkQueue, envelope.ToByteArray(), ct);

        logger.LogInformation(
            "[{ClientId}] Comms: Sent {Type} to {Channel}",
            session.ChargerId,
            nameof(CommsMessageType.OcppFrame),
            options.WorkQueue);
    }

    public Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        var route = new ChargerRoute(instance.RoutingKey, session.ConnectionId, session.Protocol);
        routeKeeper.Untrack(session.ChargerId, route);
        return routeTable.UnregisterAsync(session.ChargerId, route, ct);
    }
}
