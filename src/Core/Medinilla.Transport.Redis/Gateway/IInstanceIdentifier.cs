namespace Medinilla.Transport.Redis.Gateway;

// Identity of the running WebApi process. Every CSMS reply for its sockets lands on
// RoutingKey, so every WebSocket hosted here shares one delivery channel.
public interface IInstanceIdentifier
{
    string InstanceId { get; }

    string RoutingKey { get; }
}
