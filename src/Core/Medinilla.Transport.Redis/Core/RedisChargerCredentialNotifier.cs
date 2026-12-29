using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Credentials;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisChargerCredentialNotifier(
    IChargerCredentialCacheWriter cache,
    ICredentialDisconnectBroadcaster broadcaster) : IChargerCredentialNotifier
{
    public async Task ChangedAsync(
        string chargerId,
        ChargerCredentialRecord record,
        bool disconnect,
        CancellationToken ct = default)
    {
        await cache.WriteAsync(chargerId, record, ct);
        if (!disconnect)
        {
            return;
        }

        await broadcaster.PublishAsync(
            chargerId,
            record.Revoked,
            record.EffectiveKeyVersion,
            ct);
    }
}
