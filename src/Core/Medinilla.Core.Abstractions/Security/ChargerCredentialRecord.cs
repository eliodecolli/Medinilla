namespace Medinilla.Core.Abstractions.Security;

public sealed record ChargerCredentialRecord(
    int Version,
    bool Revoked,
    byte[] Salt,
    byte[] Hash,
    int Iterations);
