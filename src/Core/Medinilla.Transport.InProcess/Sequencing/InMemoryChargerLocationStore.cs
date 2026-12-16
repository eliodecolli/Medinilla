using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess;

internal sealed class InMemoryChargerLocationStore : IChargerLocationStore
{
    private const int PruneThreshold = 1024;
    private const int MaxRefreshEntries = 10_000;

    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<string, LocationEntry> _locations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RefreshRecord> _refreshed = new(StringComparer.Ordinal);

    private sealed record LocationEntry(ChargerConnection Connection, long WrittenAtTimestamp);

    private sealed record RefreshRecord(string ConnectionId, long RefreshedAtTimestamp);

    public InMemoryChargerLocationStore(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<ChargerConnection?> GetAsync(string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            if (!_locations.TryGetValue(chargerId, out var entry))
            {
                return Task.FromResult<ChargerConnection?>(null);
            }

            if (IsLocationExpired(entry, now))
            {
                _locations.Remove(chargerId);
                return Task.FromResult<ChargerConnection?>(null);
            }

            return Task.FromResult<ChargerConnection?>(entry.Connection);
        }
    }

    public Task<LocationUpdate> ObserveAsync(
        string chargerId,
        ChargerConnection seen,
        CancellationToken ct = default,
        bool bypassRefreshThrottle = false)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            if (!bypassRefreshThrottle && IsRecentlyRefreshed(chargerId, seen.ConnectionId, now))
            {
                // A frame from a just-replaced connection may be reported Refreshed instead of Stale; the frame path does nothing for both.
                return Task.FromResult(LocationUpdate.Refreshed);
            }

            var current = ReadCurrent(chargerId, now);

            var update = current switch
            {
                null => LocationUpdate.Created,
                _ when current.ConnectionId == seen.ConnectionId => LocationUpdate.Refreshed,
                _ when seen.ConnectedAtUnixMs > current.ConnectedAtUnixMs => LocationUpdate.Replaced,
                _ => LocationUpdate.Stale,
            };

            if (update == LocationUpdate.Stale)
            {
                return Task.FromResult(LocationUpdate.Stale);
            }

            if (!bypassRefreshThrottle && update == LocationUpdate.Refreshed && IsRecentlyRefreshed(chargerId, seen.ConnectionId, now))
            {
                return Task.FromResult(LocationUpdate.Refreshed);
            }

            _locations[chargerId] = new LocationEntry(seen, now);
            RecordRefresh(chargerId, seen.ConnectionId, now);

            return Task.FromResult(update);
        }
    }

    public Task<bool> TryRemoveAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            if (!_locations.TryGetValue(chargerId, out var entry))
            {
                return Task.FromResult(false);
            }

            if (IsLocationExpired(entry, now))
            {
                _locations.Remove(chargerId);
                return Task.FromResult(false);
            }

            if (entry.Connection.ConnectionId != connectionId)
            {
                return Task.FromResult(false);
            }

            _locations.Remove(chargerId);
            if (_refreshed.TryGetValue(chargerId, out var refresh) && refresh.ConnectionId == connectionId)
            {
                _refreshed.Remove(chargerId);
            }

            return Task.FromResult(true);
        }
    }

    private ChargerConnection? ReadCurrent(string chargerId, long now)
    {
        if (!_locations.TryGetValue(chargerId, out var entry))
        {
            return null;
        }

        if (IsLocationExpired(entry, now))
        {
            _locations.Remove(chargerId);
            return null;
        }

        return entry.Connection;
    }

    private bool IsLocationExpired(LocationEntry entry, long now)
        => _timeProvider.GetElapsedTime(entry.WrittenAtTimestamp, now) >= OcppSequencing.LocationTtl;

    private bool IsRecentlyRefreshed(string chargerId, string connectionId, long now)
    {
        if (!_refreshed.TryGetValue(chargerId, out var entry) || entry.ConnectionId != connectionId)
        {
            return false;
        }

        var elapsed = _timeProvider.GetElapsedTime(entry.RefreshedAtTimestamp, now);
        return elapsed >= TimeSpan.Zero && elapsed < OcppSequencing.LocationRefreshInterval;
    }

    private void RecordRefresh(string chargerId, string connectionId, long now)
    {
        if (_refreshed.Count >= PruneThreshold)
        {
            PruneRefreshEntries(now);
        }

        _refreshed[chargerId] = new RefreshRecord(connectionId, now);

        if (_refreshed.Count > MaxRefreshEntries)
        {
            PruneRefreshEntries(now);
            if (_refreshed.Count > MaxRefreshEntries)
            {
                _refreshed.Clear();
            }
        }
    }

    private void PruneRefreshEntries(long now)
    {
        var expired = _refreshed
            .Where(entry => _timeProvider.GetElapsedTime(entry.Value.RefreshedAtTimestamp, now) >= OcppSequencing.LocationRefreshInterval)
            .Select(entry => entry.Key)
            .ToList();

        foreach (var key in expired)
        {
            _refreshed.Remove(key);
        }
    }
}
