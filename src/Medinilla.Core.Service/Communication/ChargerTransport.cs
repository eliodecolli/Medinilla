using Google.Protobuf;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.RealTime;

namespace Medinilla.Core.Service.Communication;

internal sealed class ChargerTransport(
    ISender sender,
    IWebSocketRoutingTable routing) : IChargerTransport
{
    public async Task<ChargerConnection?> LocateAsync(string chargerId, CancellationToken ct = default)
    {
        var route = await routing.GetRouteAsync(chargerId, ct);
        return route is null
            ? null
            : new ChargerConnection(route.Queue, route.ConnectionId.ToString());
    }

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

        await sender.SendAsync(to.ResponseQueue, queued.ToByteArray(), ct);
    }
}
