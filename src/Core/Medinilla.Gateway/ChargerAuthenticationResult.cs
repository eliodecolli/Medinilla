namespace Medinilla.Gateway;

public enum ChargerAuthenticationStatus
{
    Allowed,
    Unknown,
    Rejected,
    InsecureTransport,
    TooManyAttempts,
    Unavailable,
}

public sealed record ChargerAuthenticationResult(
    ChargerAuthenticationStatus Status,
    int? CredentialVersion = null)
{
    public bool IsAllowed => Status == ChargerAuthenticationStatus.Allowed;

    public static ChargerAuthenticationResult Allow(int? credentialVersion) =>
        new(ChargerAuthenticationStatus.Allowed, credentialVersion);

    public static ChargerAuthenticationResult Unknown { get; } =
        new(ChargerAuthenticationStatus.Unknown);

    public static ChargerAuthenticationResult Rejected { get; } =
        new(ChargerAuthenticationStatus.Rejected);

    public static ChargerAuthenticationResult InsecureTransport { get; } =
        new(ChargerAuthenticationStatus.InsecureTransport);

    public static ChargerAuthenticationResult TooManyAttempts { get; } =
        new(ChargerAuthenticationStatus.TooManyAttempts);

    public static ChargerAuthenticationResult Unavailable { get; } =
        new(ChargerAuthenticationStatus.Unavailable);
}
