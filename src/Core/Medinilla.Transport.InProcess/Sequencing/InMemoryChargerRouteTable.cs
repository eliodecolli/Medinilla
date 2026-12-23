using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess;

internal sealed class InMemoryChargerRouteTable : IChargerRouteTable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ChargerRoute> _routes = new(StringComparer.Ordinal);

    public Task<ChargerRoute?> GetAsync(string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _routes.TryGetValue(chargerId, out var route);
            return Task.FromResult(route);
        }
    }

    public Task RegisterAsync(string chargerId, ChargerRoute route, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _routes[chargerId] = route;
        }

        return Task.CompletedTask;
    }

    public Task RefreshAsync(string chargerId, ChargerRoute route, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_routes.ContainsKey(chargerId))
            {
                _routes[chargerId] = route;
            }
        }

        return Task.CompletedTask;
    }

    public Task UnregisterAsync(string chargerId, ChargerRoute route, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_routes.TryGetValue(chargerId, out var current) && current == route)
            {
                _routes.Remove(chargerId);
            }
        }

        return Task.CompletedTask;
    }
}
