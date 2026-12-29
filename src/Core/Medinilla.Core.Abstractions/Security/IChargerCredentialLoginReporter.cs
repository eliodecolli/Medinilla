namespace Medinilla.Core.Abstractions.Security;

public interface IChargerCredentialLoginReporter
{
    Task ReportPendingKeyLoginAsync(
        string chargerId,
        int keyVersion,
        CancellationToken ct = default);
}
