using Medinilla.Core.Abstractions.Security;

namespace Medinilla.Gateway;

internal sealed class UnavailableChargerCredentialSource : IChargerCredentialSource
{
    public Task<ChargerCredentialLookupResult> GetAsync(
        string chargerId,
        bool refresh,
        CancellationToken ct = default) =>
        Task.FromResult(ChargerCredentialLookupResult.Unavailable);
}
