namespace Medinilla.Core.Abstractions.Sequencing;

public interface IChargerLocationStore
{
    Task<ChargerConnection?> GetAsync(string chargerId, CancellationToken ct = default);

    Task<LocationUpdate> ObserveAsync(string chargerId, ChargerConnection seen, CancellationToken ct = default, bool bypassRefreshThrottle = false);

    Task<bool> TryRemoveAsync(string chargerId, string connectionId, CancellationToken ct = default);
}
