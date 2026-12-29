using Medinilla.Core.Abstractions.Security;

namespace Medinilla.Core.Services;

internal sealed class NoOpChargerCredentialNotifier : IChargerCredentialNotifier
{
    public Task ChangedAsync(
        string chargerId,
        ChargerCredentialRecord record,
        bool disconnect,
        CancellationToken ct = default) => Task.CompletedTask;
}
