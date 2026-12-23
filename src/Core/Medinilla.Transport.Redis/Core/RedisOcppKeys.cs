namespace Medinilla.Transport.Redis.Core;

internal static class RedisOcppKeys
{
    public static string Route(string chargerId) => $"medinilla.ocpp.route.{chargerId}";
}
