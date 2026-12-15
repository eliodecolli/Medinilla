using Google.Protobuf;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.RealTime;

namespace Medinilla.Core.Service.Communication;

internal sealed class ChargerTransport(IMessagePublisher publisher) : IChargerTransport
{
    public async Task SendAsync(string chargerId, ChargerConnection to, byte[] ocppFrame, CancellationToken ct = default)
    {
        var comms = new Comms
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
