using Medinilla.Core.Abstractions.Security;

namespace Medinilla.Core.Services;

public sealed class DatabaseChargerCredentialLoginReporter(
    IChargerCredentialRotationService rotations) : IChargerCredentialLoginReporter
{
    public Task ReportPendingKeyLoginAsync(
        string chargerId,
        int keyVersion,
        CancellationToken ct = default) =>
        rotations.PromotePendingKeyAsync(chargerId, keyVersion, ct);
}
