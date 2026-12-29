namespace Medinilla.Core.Abstractions.Security;

public enum ChargerCredentialLookupStatus
{
    Found,
    Unknown,
    Unavailable,
}

public sealed record ChargerCredentialLookupResult(
    ChargerCredentialLookupStatus Status,
    ChargerCredentialRecord? Record)
{
    public static ChargerCredentialLookupResult Found(ChargerCredentialRecord record) =>
        new(ChargerCredentialLookupStatus.Found, record);

    public static ChargerCredentialLookupResult Unknown { get; } =
        new(ChargerCredentialLookupStatus.Unknown, null);

    public static ChargerCredentialLookupResult Unavailable { get; } =
        new(ChargerCredentialLookupStatus.Unavailable, null);
}

public interface IChargerCredentialSource
{
    Task<ChargerCredentialLookupResult> GetAsync(
        string chargerId,
        bool refresh,
        CancellationToken ct = default);
}
