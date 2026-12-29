namespace Medinilla.Core.Services;

public sealed record ChargerProvisionedResult(Guid ChargerId, int Version, bool Propagated);

public sealed record ChargerCredentialChangeResult(int Version, bool Propagated);

public interface IChargerProvisioningService
{
    Task<Guid> CreateAccountAsync(string name, CancellationToken ct = default);

    Task<ChargerProvisionedResult> CreateChargerAsync(
        Guid accountId,
        string clientIdentifier,
        byte[] password,
        CancellationToken ct = default);

    Task<ChargerCredentialChangeResult> SetPasswordAsync(
        string clientIdentifier,
        byte[] password,
        CancellationToken ct = default);

    Task<ChargerCredentialChangeResult> RevokeCredentialAsync(
        string clientIdentifier,
        CancellationToken ct = default);
}
