using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;

namespace Medinilla.Services.Monolith;

public sealed class GatewayChargerCredentialNotifier(
    IChargerConnections connections) : IChargerCredentialNotifier
{
    public Task ChangedAsync(
        string chargerId,
        ChargerCredentialRecord record,
        bool disconnect,
        CancellationToken ct = default)
    {
        if (!disconnect)
        {
            return Task.CompletedTask;
        }

        var reason = record.Revoked ? "Credential revoked" : "Credential changed";
        return connections.CloseAsync(chargerId, reason, ct);
    }
}
