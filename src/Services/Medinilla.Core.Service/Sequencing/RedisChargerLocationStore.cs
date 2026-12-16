using Medinilla.Core.Abstractions.Sequencing;
using StackExchange.Redis;
using System.Globalization;

namespace Medinilla.Core.Service.Sequencing;

internal sealed class RedisChargerLocationStore : IChargerLocationStore
{
    private const int MaxObserveAttempts = 3;
    private const int PruneThreshold = 1024;
    private const int MaxRefreshEntries = 10_000;

    private readonly IDatabase _db;
    private readonly TimeProvider _timeProvider;
    private readonly object _refreshGate = new();
    private readonly Dictionary<string, RefreshRecord> _refreshed = new();

    private sealed record RefreshRecord(string ConnectionId, long RefreshedAtUnixMs);

    public RedisChargerLocationStore(ConnectionMultiplexer producerMux)
        : this(producerMux.GetDatabase())
    {
    }

    internal RedisChargerLocationStore(IDatabase db, TimeProvider? timeProvider = null)
    {
        _db = db;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ChargerConnection?> GetAsync(string chargerId, CancellationToken ct = default)
    {
        var value = await _db.StringGetAsync(RedisOcppKeys.Location(chargerId)).WaitAsync(ct);
        return value.IsNull ? null : Parse(value.ToString());
    }

    public async Task<LocationUpdate> ObserveAsync(
        string chargerId,
        ChargerConnection seen,
        CancellationToken ct = default,
        bool bypassRefreshThrottle = false)
    {
        if (!bypassRefreshThrottle && IsRecentlyRefreshed(chargerId, seen.ConnectionId))
        {
            // A frame from a just-replaced connection may be reported Refreshed instead of Stale; the frame path does nothing for both.
            return LocationUpdate.Refreshed;
        }

        var key = RedisOcppKeys.Location(chargerId);

        for (var attempt = 0; attempt < MaxObserveAttempts; attempt++)
        {
            var currentValue = await _db.StringGetAsync(key).WaitAsync(ct);
            var current = currentValue.IsNull ? null : Parse(currentValue.ToString());

            var update = current switch
            {
                null => LocationUpdate.Created,
                _ when current.ConnectionId == seen.ConnectionId => LocationUpdate.Refreshed,
                _ when seen.ConnectedAtUnixMs > current.ConnectedAtUnixMs => LocationUpdate.Replaced,
                _ => LocationUpdate.Stale,
            };

            if (update == LocationUpdate.Stale)
            {
                return LocationUpdate.Stale;
            }

            if (!bypassRefreshThrottle && update == LocationUpdate.Refreshed && IsRecentlyRefreshed(chargerId, seen.ConnectionId))
            {
                return LocationUpdate.Refreshed;
            }

            var transaction = _db.CreateTransaction();
            transaction.AddCondition(currentValue.IsNull
                ? Condition.KeyNotExists(key)
                : Condition.StringEqual(key, currentValue));
            _ = transaction.StringSetAsync(key, Format(seen), OcppSequencing.LocationTtl);

            if (await transaction.ExecuteAsync().WaitAsync(ct))
            {
                RecordRefresh(chargerId, seen.ConnectionId);
                return update;
            }
        }

        return LocationUpdate.Stale;
    }

    public async Task<bool> TryRemoveAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        var key = RedisOcppKeys.Location(chargerId);
        var currentValue = await _db.StringGetAsync(key).WaitAsync(ct);
        if (currentValue.IsNull)
        {
            return false;
        }

        var current = Parse(currentValue.ToString());
        if (current is null || current.ConnectionId != connectionId)
        {
            return false;
        }

        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(key, currentValue));
        _ = transaction.KeyDeleteAsync(key);

        var removed = await transaction.ExecuteAsync().WaitAsync(ct);
        if (removed)
        {
            lock (_refreshGate)
            {
                if (_refreshed.TryGetValue(chargerId, out var entry) && entry.ConnectionId == connectionId)
                {
                    _refreshed.Remove(chargerId);
                }
            }
        }

        return removed;
    }

    private bool IsRecentlyRefreshed(string chargerId, string connectionId)
    {
        var now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        lock (_refreshGate)
        {
            if (!_refreshed.TryGetValue(chargerId, out var entry) || entry.ConnectionId != connectionId)
            {
                return false;
            }

            var elapsed = now - entry.RefreshedAtUnixMs;
            return elapsed >= 0 && elapsed < (long)OcppSequencing.LocationRefreshInterval.TotalMilliseconds;
        }
    }

    private void RecordRefresh(string chargerId, string connectionId)
    {
        var now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        lock (_refreshGate)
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
    }

    private void PruneRefreshEntries(long now)
    {
        var interval = (long)OcppSequencing.LocationRefreshInterval.TotalMilliseconds;
        var expired = _refreshed
            .Where(entry => now - entry.Value.RefreshedAtUnixMs >= interval)
            .Select(entry => entry.Key)
            .ToList();

        foreach (var key in expired)
        {
            _refreshed.Remove(key);
        }
    }

    private static string Format(ChargerConnection connection)
        => $"{connection.RoutingKey}|{connection.ConnectionId}|{connection.ConnectedAtUnixMs}";

    private static ChargerConnection? Parse(string value)
    {
        var last = value.LastIndexOf('|');
        if (last <= 0)
        {
            return null;
        }

        var second = value.LastIndexOf('|', last - 1);
        if (second < 0)
        {
            return null;
        }

        if (!long.TryParse(value[(last + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var connectedAt))
        {
            return null;
        }

        var connectionId = value[(second + 1)..last];
        if (connectionId.Length == 0)
        {
            return null;
        }

        return new ChargerConnection(value[..second], connectionId, connectedAt);
    }
}
