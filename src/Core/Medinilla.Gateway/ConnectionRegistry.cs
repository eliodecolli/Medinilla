using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Medinilla.Gateway;

internal sealed class ConnectionRegistry(ILogger<ConnectionRegistry> logger) : IChargerConnections
{
    private readonly ConcurrentDictionary<string, (string ConnectionId, ChargerSocket Socket)> _connections = new();

    // Last registration wins: a reconnecting charger replaces its stale socket.
    public void Register(string chargerId, string connectionId, ChargerSocket socket)
    {
        _connections.AddOrUpdate(chargerId, (connectionId, socket), (_, _) => (connectionId, socket));
    }

    // A stale connection's teardown must not remove its successor.
    public void Remove(string chargerId, string connectionId)
    {
        if (_connections.TryGetValue(chargerId, out var connection) && connection.ConnectionId == connectionId)
        {
            _connections.TryRemove(KeyValuePair.Create(chargerId, connection));
        }
    }

    public async Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
    {
        if (!_connections.TryGetValue(chargerId, out var connection))
        {
            logger.LogWarning("[{ClientId}] No connection for delivery - dropping", chargerId);
            return false;
        }

        if (!string.Equals(connection.ConnectionId, connectionId, StringComparison.Ordinal))
        {
            logger.LogWarning(
                "[{ClientId}] Dropping delivery for connection {Delivered}, ours is {Ours}",
                chargerId, connectionId, connection.ConnectionId);
            return false;
        }

        return await connection.Socket.WriteAsync(frame);
    }
}
