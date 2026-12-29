namespace Medinilla.Core.Ocpp16.Configuration;

public static class ConfigurationKeyNames
{
    public const string AuthorizationKey = "AuthorizationKey";

    public const string RotateAuthorizationKey = "RotateAuthorizationKey";

    public const int MaxKeyLength = 50;

    public const int MaxValueLength = 500;

    public static bool IsAuthorizationKey(string? key) =>
        key is not null &&
        string.Equals(key.Trim(), AuthorizationKey, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeKey(string key) => key.Trim().ToUpperInvariant();
}
