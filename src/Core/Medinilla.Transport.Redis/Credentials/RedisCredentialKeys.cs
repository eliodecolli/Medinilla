namespace Medinilla.Transport.Redis.Credentials;

internal static class RedisCredentialKeys
{
    public const string VersionField = "v";
    public const string RecordField = "r";
    public const string DisconnectChannel = "medinilla.ocpp.credential.disconnect";

    public static string Cache(string chargerId) => $"medinilla.ocpp.credential.{chargerId}";
}
