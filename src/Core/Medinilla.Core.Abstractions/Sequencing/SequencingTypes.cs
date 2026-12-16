namespace Medinilla.Core.Abstractions.Sequencing;

public enum CallDirection { Inbound, Outbound }

public readonly record struct ActiveCall(string MessageId, string ConnectionId);

public sealed record OutboundCall(string MessageId, string Action, byte[] Payload);

public enum LocationUpdate { Created, Replaced, Refreshed, Stale }

public sealed record ChargerConnection(string RoutingKey, string ConnectionId, long ConnectedAtUnixMs);

public sealed record IngressFrame(string ChargerId, string ConnectionId, string RoutingKey, long ConnectedAtUnixMs, byte[] Payload);

public static class OcppSequencing
{
    public static readonly TimeSpan ActiveKeyTtl = TimeSpan.FromSeconds(100);
    public static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);
    // Chargers heartbeat every 60 s (BootNotificationAction), so a connected charger always refreshes well inside the TTL.
    public static readonly TimeSpan LocationTtl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LocationRefreshInterval = TimeSpan.FromSeconds(60);
}
