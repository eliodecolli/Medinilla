using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.InProcess;

internal sealed class InProcessChargerTransport(
    IChargerConnections connections,
    ILogger<InProcessChargerTransport> logger) : IChargerTransport
{
    public async Task SendAsync(string chargerId, ChargerConnection to, byte[] ocppFrame, CancellationToken ct = default)
    {
        var sent = await connections.SendAsync(chargerId, to.ConnectionId, ocppFrame, ct);
        if (!sent)
        {
            logger.LogWarning(
                "Dropping outbound frame for charger {ChargerId}; connection {ConnectionId} is not live.",
                chargerId,
                to.ConnectionId);
        }
    }
}
