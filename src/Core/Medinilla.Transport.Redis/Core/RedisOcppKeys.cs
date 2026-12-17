namespace Medinilla.Transport.Redis.Core;

internal static class RedisOcppKeys
{
    public static string Location(string chargerId) => $"medinilla.ocpp.location.{chargerId}";
}
