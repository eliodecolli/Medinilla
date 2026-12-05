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

    // Outside the out.* prefix so no charger ID can collide with it.
    public const string ReadyQueue = "medinilla.ocpp.ready";

    public static string OutboundQueue(string chargerId) => $"medinilla.ocpp.out.{chargerId}";

    public static string ActiveKey(CallDirection direction, string chargerId) => direction switch
    {
        CallDirection.Inbound => $"medinilla.ocpp.active.in.{chargerId}",
        CallDirection.Outbound => $"medinilla.ocpp.active.out.{chargerId}",
        _ => throw new ArgumentOutOfRangeException(nameof(direction)),
    };
}
