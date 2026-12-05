namespace Medinilla.RealTime;

public sealed record ChargerRoute(string Queue, Guid ConnectionId);

/// <summary>
/// Maps a charger to the response queue of the WebApi instance currently hosting
/// its WebSocket. Entries are TTL'd; the owning instance keeps them alive.
/// </summary>
public interface IWebSocketRoutingTable
{
    /// <summary>
    /// Points <paramref name="clientId"/> at <paramref name="queue"/> on behalf of one
    /// connection. A later registration for the same charger supersedes this one.
    /// </summary>
    Task RegisterAsync(string clientId, Guid connectionId, string queue, CancellationToken hostCt = default);

    /// <summary>
    /// Drops the entry only while <paramref name="connectionId"/> still owns it, so a
    /// stale connection's teardown cannot remove its successor's entry.
    /// </summary>
    Task UnregisterAsync(string clientId, Guid connectionId, CancellationToken ct = default);

    /// <summary>Returns null when no instance currently hosts the charger.</summary>
    [Obsolete("Use GetRouteAsync.")]
    Task<string?> GetResponseQueueAsync(string clientId, CancellationToken ct = default);

    // Null when no instance hosts the charger. Stored value is "queue|connectionId".
    Task<ChargerRoute?> GetRouteAsync(string clientId, CancellationToken ct = default);

    /// <summary>SETEX primitive — the caller drives the cadence.</summary>
    Task RefreshEntryAsync(string clientId, CancellationToken ct = default);
}
