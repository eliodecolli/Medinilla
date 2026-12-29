namespace Medinilla.Core.Abstractions.Sequencing;

public sealed record ChargerRoute(string RoutingKey, string ConnectionId, string Protocol);

public sealed record IngressFrame(string ChargerId, string ConnectionId, string RoutingKey, byte[] Payload);

public static class OcppSequencing
{
    // Only cleans up leaked entries; queued outbound calls can wait several call timeouts before their reply arrives.
    public static readonly TimeSpan RoutingEntryTtl = TimeSpan.FromHours(1);
    public static readonly TimeSpan RouteTtl = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan RouteRefreshInterval = TimeSpan.FromSeconds(30);
}
