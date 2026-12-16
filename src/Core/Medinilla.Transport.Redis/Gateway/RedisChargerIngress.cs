using Google.Protobuf;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.RealTime;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.Logging;
using CommsMessage = Medinilla.Transport.Redis.Comms.Comms;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class RedisChargerIngress(
    IMessagePublisher publisher,
    IInstanceIdentifier instance,
    RedisTransportOptions options,
    ILogger<RedisChargerIngress> logger) : IChargerIngress
{
    public Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
        => PublishCommsAsync(session, CommsMessageType.ClientConnect, null, ct);

    public Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
        => PublishCommsAsync(session, CommsMessageType.OcppFrame, frame, ct);

    public Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
        => PublishCommsAsync(session, CommsMessageType.ClientDisconnect, null, ct);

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
                ConnectedAtUnixMs = session.ConnectedAtUnixMs,
                Protocol = session.Protocol,
            },
        };

        await publisher.PublishAsync(options.IngressChannel, envelope.ToByteArray(), ct);

        logger.LogInformation(
            "[{ClientId}] Comms: Sent {Type} to {Channel}",
            session.ChargerId,
            Enum.GetName(type),
            options.IngressChannel);
    }
}
