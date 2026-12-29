namespace Medinilla.Core.Abstractions.Security;

public sealed record ChargerKeyRotationStartResult(int Version, int KeyVersion, bool Propagated);

public interface IChargerCredentialRotationService
{
    Task<ChargerKeyRotationStartResult> StartRotationAsync(
        string clientIdentifier,
        byte[] newKey,
        string messageId,
        bool replacePending,
        CancellationToken ct = default);

    Task<bool> AcceptRotationAsync(
        string clientIdentifier,
        string messageId,
        CancellationToken ct = default);

    Task<bool> RejectRotationAsync(
        string clientIdentifier,
        string messageId,
        CancellationToken ct = default);

    Task<bool> CancelPendingRotationAsync(
        string clientIdentifier,
        string messageId,
        CancellationToken ct = default);

    Task<bool> PromotePendingKeyAsync(
        string clientIdentifier,
        int keyVersion,
        CancellationToken ct = default);
}
