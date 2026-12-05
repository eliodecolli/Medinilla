using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using System.Collections.Concurrent;

namespace Medinilla.RealTime.Redis;

internal sealed class RedisWebSocketRoutingTable(
    IDatabase db,
    ILogger<RedisWebSocketRoutingTable> logger) : IWebSocketRoutingTable
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RefreshDue = TimeSpan.FromSeconds(30);

    private const string KeyPrefix = "medinilla.ws.routing";

    private sealed class Entry(Guid connectionId, string queue, CancellationTokenSource cts)
    {
        public Guid ConnectionId { get; } = connectionId;
        public string Queue { get; } = queue;
        public CancellationTokenSource Cts { get; } = cts;
    }

    private static string Key(string clientId) => $"{KeyPrefix}.{clientId}";

    public async Task RegisterAsync(string clientId, Guid connectionId, string queue, CancellationToken hostCt = default)
    {
        await db.StringSetAsync(Key(clientId), Value(queue, connectionId), Ttl);

        // A re-register for the same charger supersedes the previous refresh loop.
        var cts = CancellationTokenSource.CreateLinkedTokenSource(hostCt);
        var entry = new Entry(connectionId, queue, cts);

        Entry? previous = null;
        _entries.AddOrUpdate(
            clientId,
            entry,
            (_, existing) =>
            {
                previous = existing;
                return entry;
            });

        if (previous is not null && !ReferenceEquals(previous, entry))
        {
            await previous.Cts.CancelAsync();
        }

        _ = Task.Run(() => RefreshLoop(clientId, entry), CancellationToken.None);
    }

    public async Task UnregisterAsync(string clientId, Guid connectionId, CancellationToken ct = default)
    {
        // Only the owning connection may tear the entry down. A stale socket whose
        // teardown runs after its successor registered must leave both the entry and
        // the key alone, or the live charger becomes unroutable.
        if (!_entries.TryGetValue(clientId, out var entry) || entry.ConnectionId != connectionId)
        {
            return;
        }

        if (!_entries.TryRemove(KeyValuePair.Create(clientId, entry)))
        {
            // Superseded between the read and the remove.
            return;
        }

        // The loop owns disposal, so cancelling here cannot race it.
        await entry.Cts.CancelAsync();

        // Delete only our own value. Another instance may already host a newer
        // connection for this charger.
        var transaction = db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(Key(clientId), Value(entry.Queue, connectionId)));
        _ = transaction.KeyDeleteAsync(Key(clientId));
        await transaction.ExecuteAsync();
    }

    public async Task<ChargerRoute?> GetRouteAsync(string clientId, CancellationToken ct = default)
    {
        var value = await db.StringGetAsync(Key(clientId));
        if (value.IsNull)
        {
            return null;
        }

        var route = Parse(value.ToString());
        return route.ConnectionId is null ? null : new ChargerRoute(route.Queue, route.ConnectionId.Value);
    }

    public Task RefreshEntryAsync(string clientId, CancellationToken ct = default)
    {
        if (_entries.TryGetValue(clientId, out var entry))
        {
            return db.StringSetAsync(Key(clientId), Value(entry.Queue, entry.ConnectionId), Ttl);
        }

        return Task.CompletedTask;
    }

    private static string Value(string queue, Guid connectionId) => $"{queue}|{connectionId}";

    private static (string Queue, Guid? ConnectionId) Parse(string value)
    {
        var separator = value.IndexOf('|');
        if (separator < 0)
        {
            // Legacy entries stored only the queue.
            return (value, null);
        }

        var queue = value[..separator];
        var connection = Guid.TryParse(value[(separator + 1)..], out var parsed) ? parsed : (Guid?)null;
        return (queue, connection);
    }

    private async Task RefreshLoop(string clientId, Entry entry)
    {
        var ct = entry.Cts.Token;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(RefreshDue, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    await RefreshEntryAsync(clientId, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Refresh failed for {ClientId}", clientId);
                }
            }
        }
        finally
        {
            entry.Cts.Dispose();
        }
    }
}
