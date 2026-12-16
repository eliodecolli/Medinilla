using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Core.Service.Sequencing;

internal static class RedisOcppKeys
{
    // Outside the out.* prefix so no charger ID can collide with it.
    public const string ReadyQueue = "medinilla.ocpp.ready";

    public static string OutboundQueue(string chargerId) => $"medinilla.ocpp.out.{chargerId}";

    public static string Location(string chargerId) => $"medinilla.ocpp.location.{chargerId}";

    public static string ActiveKey(CallDirection direction, string chargerId) => direction switch
    {
        CallDirection.Inbound => $"medinilla.ocpp.active.in.{chargerId}",
        CallDirection.Outbound => $"medinilla.ocpp.active.out.{chargerId}",
        _ => throw new ArgumentOutOfRangeException(nameof(direction)),
    };
}
