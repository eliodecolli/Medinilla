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

        if (record.Revoked)
        {
            return connections.CloseAsync(chargerId, "Credential revoked", ct);
        }

        return connections.CloseAsync(
            chargerId,
            "Credential changed",
            record.EffectiveKeyVersion,
            ct);
    }
}
