namespace Medinilla.Transport.Redis.Gateway;

// Generated once per host start. Deliberately not configurable (config would
// collide across replicas) and not persisted (a new instance is a new channel;
// orphaned routing entries TTL out on their own).
internal sealed class InstanceIdentifier : IInstanceIdentifier
{
    public string InstanceId { get; } = Guid.NewGuid().ToString("N")[..8];

    public string RoutingKey => $"medinilla.ws.{InstanceId}.response";
}
