using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess;

internal sealed class InMemoryRoutingTableStore
{
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed record Entry(string Value, long WrittenAtTimestamp);

    public InMemoryRoutingTableStore(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task Add(string messageId, string value)
    {
        var now = _timeProvider.GetTimestamp();
        lock (_gate)
        {
            _entries[messageId] = new Entry(value, now);
        }

        return Task.CompletedTask;
    }

    public Task Remove(string messageId)
    {
        lock (_gate)
        {
            _entries.Remove(messageId);
        }

        return Task.CompletedTask;
    }

    public Task<string?> TryGetValue(string messageId)
    {
        var now = _timeProvider.GetTimestamp();
        lock (_gate)
        {
            if (!_entries.TryGetValue(messageId, out var entry))
            {
                return Task.FromResult<string?>(null);
            }

            if (_timeProvider.GetElapsedTime(entry.WrittenAtTimestamp, now) >= OcppSequencing.RoutingEntryTtl)
            {
                _entries.Remove(messageId);
                return Task.FromResult<string?>(null);
            }

            return Task.FromResult<string?>(entry.Value);
        }
    }
}

internal sealed class InMemoryRoutingTable : BaseOcppRoutingTable
{
    private readonly InMemoryRoutingTableStore _store;

    public InMemoryRoutingTable()
        : this(new InMemoryRoutingTableStore())
    {
    }

    public InMemoryRoutingTable(TimeProvider timeProvider)
        : this(new InMemoryRoutingTableStore(timeProvider))
    {
    }

    public InMemoryRoutingTable(InMemoryRoutingTableStore store)
    {
        _store = store;
    }

    public override Task Add(string messageId, string value) => _store.Add(messageId, value);

    public override Task Remove(string messageId) => _store.Remove(messageId);

    public override Task<string?> TryGetValue(string messageId) => _store.TryGetValue(messageId);
}
