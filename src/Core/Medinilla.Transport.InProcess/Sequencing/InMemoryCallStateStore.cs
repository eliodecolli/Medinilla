using System.Runtime.CompilerServices;
using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess;

internal sealed class InMemoryCallStateStore : ICallStateStore
{
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<(CallDirection Direction, string ChargerId), Entry> _entries = new();

    private sealed record Entry(ActiveCall Call, long AcquiredAtTimestamp);

    public InMemoryCallStateStore(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<bool> TryAcquireAsync(CallDirection direction, string chargerId, ActiveCall call, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            var key = (direction, chargerId);
            if (_entries.TryGetValue(key, out var existing))
            {
                if (!IsExpired(existing, now))
                {
                    return Task.FromResult(false);
                }

                _entries.Remove(key);
            }

            _entries[key] = new Entry(call, now);
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryReplaceAsync(
        CallDirection direction,
        string chargerId,
        ActiveCall expected,
        ActiveCall replacement,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            var key = (direction, chargerId);
            if (!_entries.TryGetValue(key, out var existing))
            {
                return Task.FromResult(false);
            }

            if (IsExpired(existing, now))
            {
                _entries.Remove(key);
                return Task.FromResult(false);
            }

            if (existing.Call != expected)
            {
                return Task.FromResult(false);
            }

            _entries[key] = new Entry(replacement, now);
            return Task.FromResult(true);
        }
    }

    public Task<ActiveCall?> GetAsync(CallDirection direction, string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            var key = (direction, chargerId);
            if (!_entries.TryGetValue(key, out var existing))
            {
                return Task.FromResult<ActiveCall?>(null);
            }

            if (IsExpired(existing, now))
            {
                _entries.Remove(key);
                return Task.FromResult<ActiveCall?>(null);
            }

            return Task.FromResult<ActiveCall?>(existing.Call);
        }
    }

    public Task<bool> TryReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();

        lock (_gate)
        {
            var key = (direction, chargerId);
            if (!_entries.TryGetValue(key, out var existing))
            {
                return Task.FromResult(false);
            }

            if (IsExpired(existing, now))
            {
                _entries.Remove(key);
                return Task.FromResult(false);
            }

            if (existing.Call != expected)
            {
                return Task.FromResult(false);
            }

            _entries.Remove(key);
            return Task.FromResult(true);
        }
    }

    public async IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ListAsync(
        CallDirection direction,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = _timeProvider.GetTimestamp();
        var snapshot = new List<(string ChargerId, ActiveCall Call, TimeSpan Age)>();

        lock (_gate)
        {
            List<(CallDirection Direction, string ChargerId)>? expired = null;

            foreach (var (key, entry) in _entries)
            {
                if (key.Direction != direction)
                {
                    continue;
                }

                var age = _timeProvider.GetElapsedTime(entry.AcquiredAtTimestamp, now);
                if (age >= OcppSequencing.ActiveKeyTtl)
                {
                    (expired ??= []).Add(key);
                    continue;
                }

                snapshot.Add((key.ChargerId, entry.Call, age));
            }

            if (expired is not null)
            {
                foreach (var key in expired)
                {
                    _entries.Remove(key);
                }
            }
        }

        await Task.CompletedTask;
        foreach (var item in snapshot)
        {
            ct.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    private bool IsExpired(Entry entry, long now)
        => _timeProvider.GetElapsedTime(entry.AcquiredAtTimestamp, now) >= OcppSequencing.ActiveKeyTtl;
}
