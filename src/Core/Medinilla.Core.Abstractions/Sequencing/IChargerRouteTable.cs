namespace Medinilla.Core.Abstractions.Sequencing;

public interface IChargerRouteTable
{
    Task<ChargerRoute?> GetAsync(string chargerId, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, ChargerRoute>> GetManyAsync(
        IEnumerable<string> chargerIds,
        CancellationToken ct = default);

    Task RegisterAsync(string chargerId, ChargerRoute route, CancellationToken ct = default);

    Task RefreshAsync(string chargerId, ChargerRoute route, CancellationToken ct = default);

    Task UnregisterAsync(string chargerId, ChargerRoute route, CancellationToken ct = default);
}
