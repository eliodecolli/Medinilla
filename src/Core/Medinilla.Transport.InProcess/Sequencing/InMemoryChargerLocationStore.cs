using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess;

// The newest connectedAt wins, and only the owning connection can remove its entry.
// Reconnects and teardowns can race even in one process.
internal sealed class InMemoryChargerLocationStore : IChargerLocationStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ChargerConnection> _locations = new(StringComparer.Ordinal);

    public Task<ChargerConnection?> GetAsync(string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _locations.TryGetValue(chargerId, out var connection);
            return Task.FromResult(connection);
        }
    }

    public Task<LocationUpdate> ObserveAsync(
        string chargerId,
        ChargerConnection seen,
        CancellationToken ct = default,
        bool bypassRefreshThrottle = false)
    {
        ct.ThrowIfCancellationRequested();

        // No refresh throttle in-process, so bypassRefreshThrottle is ignored.
        lock (_gate)
        {
            if (!_locations.TryGetValue(chargerId, out var current))
            {
                _locations[chargerId] = seen;
                return Task.FromResult(LocationUpdate.Created);
            }

            if (current.ConnectionId == seen.ConnectionId)
            {
                return Task.FromResult(LocationUpdate.Refreshed);
            }

            if (seen.ConnectedAtUnixMs > current.ConnectedAtUnixMs)
            {
                _locations[chargerId] = seen;
                return Task.FromResult(LocationUpdate.Replaced);
            }

            return Task.FromResult(LocationUpdate.Stale);
        }
    }

    public Task<bool> TryRemoveAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_locations.TryGetValue(chargerId, out var current)
                || current.ConnectionId != connectionId)
            {
                return Task.FromResult(false);
            }

            _locations.Remove(chargerId);
            return Task.FromResult(true);
        }
    }
}
