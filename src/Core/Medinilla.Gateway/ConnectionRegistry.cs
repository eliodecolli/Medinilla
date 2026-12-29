using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging;

namespace Medinilla.Gateway;

internal sealed class ConnectionRegistry(ILogger<ConnectionRegistry> logger) : IChargerConnections
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ChargerConnections> _chargers = new();

    // Last registration wins: a reconnecting charger closes its stale socket.
    public void Register(string chargerId, string connectionId, ChargerSocket socket)
    {
        ChargerSocket? replaced = null;
        lock (_lock)
        {
            if (!_chargers.TryGetValue(chargerId, out var connections))
            {
                connections = new ChargerConnections();
                _chargers[chargerId] = connections;
            }

            connections.Sockets[connectionId] = socket;
            if (connections.Latest is { } previous && previous.ConnectionId != connectionId)
            {
                replaced = previous.Socket;
            }
            connections.Latest = (connectionId, socket);
        }

        if (replaced is not null)
        {
            _ = replaced.CloseAsync("Superseded by a new connection");
        }
    }

    // A stale connection's teardown must not remove its successor.
    public void Remove(string chargerId, string connectionId)
    {
        lock (_lock)
        {
            if (!_chargers.TryGetValue(chargerId, out var connections))
            {
                return;
            }

            connections.Sockets.Remove(connectionId);
            if (connections.Latest is { } latest && latest.ConnectionId == connectionId)
            {
                connections.Latest = null;
            }
            if (connections.Sockets.Count == 0)
            {
                _chargers.Remove(chargerId);
            }
        }
    }

    public async Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
    {
        ChargerSocket socket;
        lock (_lock)
        {
            if (!_chargers.TryGetValue(chargerId, out var connections) || connections.Latest is not { } latest)
            {
                logger.LogWarning("[{ClientId}] No connection for delivery - dropping", chargerId);
                return false;
            }

            if (!string.Equals(latest.ConnectionId, connectionId, StringComparison.Ordinal))
            {
                logger.LogWarning(
                    "[{ClientId}] Dropping delivery for connection {Delivered}, ours is {Ours}",
                    chargerId, connectionId, latest.ConnectionId);
                return false;
            }

            socket = latest.Socket;
        }

        return await socket.WriteAsync(frame);
    }

    public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default) =>
        CloseAsync(chargerId, reason, keepCredentialKeyVersion: null, ct);

    public async Task CloseAsync(
        string chargerId,
        string reason,
        int? keepCredentialKeyVersion,
        CancellationToken ct = default)
    {
        ChargerSocket[] sockets;
        lock (_lock)
        {
            if (!_chargers.TryGetValue(chargerId, out var connections))
            {
                return;
            }

            sockets = connections.Sockets.Values
                .Where(socket =>
                    keepCredentialKeyVersion is null
                    || socket.CredentialKeyVersion is null
                    || socket.CredentialKeyVersion < keepCredentialKeyVersion)
                .ToArray();
        }

        if (sockets.Length == 0)
        {
            return;
        }

        await Task.WhenAll(sockets.Select(socket => socket.CloseAsync(reason, ct)));
    }

    private sealed class ChargerConnections
    {
        public Dictionary<string, ChargerSocket> Sockets { get; } = new();

        public (string ConnectionId, ChargerSocket Socket)? Latest { get; set; }
    }
}
