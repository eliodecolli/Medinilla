using Medinilla.Core.Abstractions.Security;

namespace Medinilla.Transport.Redis.Credentials;

internal interface IChargerCredentialCacheReader
{
    Task<ChargerCredentialRecord?> GetAsync(string chargerId, CancellationToken ct = default);
}

internal interface IChargerCredentialCacheWriter
{
    Task WriteAsync(
        string chargerId,
        ChargerCredentialRecord record,
        CancellationToken ct = default);
}
