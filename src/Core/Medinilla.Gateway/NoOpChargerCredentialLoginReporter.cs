using Medinilla.Core.Abstractions.Security;

namespace Medinilla.Gateway;

internal sealed class NoOpChargerCredentialLoginReporter : IChargerCredentialLoginReporter
{
    public Task ReportPendingKeyLoginAsync(
        string chargerId,
        int keyVersion,
        CancellationToken ct = default) => Task.CompletedTask;
}
