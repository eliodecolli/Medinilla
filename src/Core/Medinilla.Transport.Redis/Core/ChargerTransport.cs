using Google.Protobuf;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Comms;
using CommsMessage = Medinilla.Transport.Redis.Comms.Comms;
using Medinilla.RealTime;

namespace Medinilla.Transport.Redis.Core;

internal sealed class ChargerTransport(IMessagePublisher publisher) : IChargerTransport
{
    public async Task SendAsync(string chargerId, ChargerConnection to, byte[] ocppFrame, CancellationToken ct = default)
    {
        var comms = new CommsMessage
        {
            MessageType = CommsMessageType.OcppFrame,
            ClientIdentifier = chargerId,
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
