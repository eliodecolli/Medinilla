namespace Medinilla.Core.Abstractions.Sequencing;

public enum LocationUpdate { Created, Replaced, Refreshed, Stale }

public sealed record ChargerConnection(string RoutingKey, string ConnectionId, long ConnectedAtUnixMs);

public sealed record IngressFrame(string ChargerId, string ConnectionId, string RoutingKey, long ConnectedAtUnixMs, byte[] Payload);

public static class OcppSequencing
{
    // Only cleans up leaked entries; queued outbound calls can wait several call timeouts before their reply arrives.
    public static readonly TimeSpan RoutingEntryTtl = TimeSpan.FromHours(1);
    // Chargers heartbeat every 60 s (BootNotificationAction), so a connected charger always refreshes well inside the TTL.
    public static readonly TimeSpan LocationTtl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LocationRefreshInterval = TimeSpan.FromSeconds(60);
}
