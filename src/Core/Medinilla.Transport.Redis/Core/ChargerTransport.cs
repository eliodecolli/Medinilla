using Google.Protobuf;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Comms;
using CommsMessage = Medinilla.Transport.Redis.Comms.Comms;
using Medinilla.Transport.Redis.Messaging;

namespace Medinilla.Transport.Redis.Core;

internal sealed class ChargerTransport(IMessagePublisher publisher) : IChargerTransport
{
    public async Task SendAsync(string chargerId, ChargerRoute to, byte[] ocppFrame, CancellationToken ct = default)
    {
        var comms = new CommsMessage
        {
            MessageType = CommsMessageType.OcppFrame,
            Payload = ByteString.CopyFrom(ocppFrame),
            ConnectionIdentifier = to.ConnectionId,
        };

        var queued = new QueuedMessageResponse
        {
            ClientIdentifier = chargerId,
            Payload = comms,
        };

        await publisher.PublishAsync(to.RoutingKey, queued.ToByteArray(), ct);
    }
}
