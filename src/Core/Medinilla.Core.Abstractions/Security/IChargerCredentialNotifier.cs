namespace Medinilla.Core.Abstractions.Security;

public interface IChargerCredentialNotifier
{
    Task ChangedAsync(
        string chargerId,
        ChargerCredentialRecord record,
        bool disconnect,
        CancellationToken ct = default);
}
