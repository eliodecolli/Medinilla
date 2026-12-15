namespace Medinilla.Core.Interfaces.Sequencing;

public enum CallDirection { Inbound, Outbound }

public readonly record struct ActiveCall(string MessageId, string ConnectionId);

public sealed record OutboundCall(string MessageId, string Action, byte[] Payload);

public sealed record ChargerConnection(string ResponseQueue, string ConnectionId);

public sealed record IngressFrame(string ChargerId, string ConnectionId, string ResponseQueue, byte[] Payload);

public static class OcppSequencing
{
    public static readonly TimeSpan ActiveKeyTtl = TimeSpan.FromSeconds(100);
    public static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);
}
