namespace Medinilla.Core.Abstractions.Security;

public sealed record ChargerCredentialRecord
{
    public ChargerCredentialRecord(
        int Version,
        bool Revoked,
        byte[] Salt,
        byte[] Hash,
        int Iterations,
        int KeyVersion = 0,
        int? PendingKeyVersion = null,
        byte[]? PendingSalt = null,
        byte[]? PendingHash = null,
        int? PendingIterations = null)
    {
        this.Version = Version;
        this.Revoked = Revoked;
        this.Salt = Salt;
        this.Hash = Hash;
        this.Iterations = Iterations;
        this.KeyVersion = KeyVersion > 0 ? KeyVersion : Version;
        this.PendingKeyVersion = PendingKeyVersion;
        this.PendingSalt = PendingSalt;
        this.PendingHash = PendingHash;
        this.PendingIterations = PendingIterations;
    }

    public int Version { get; init; }

    public bool Revoked { get; init; }

    public byte[] Salt { get; init; }

    public byte[] Hash { get; init; }

    public int Iterations { get; init; }

    public int KeyVersion { get; init; }

    public int? PendingKeyVersion { get; init; }

    public byte[]? PendingSalt { get; init; }

    public byte[]? PendingHash { get; init; }

    public int? PendingIterations { get; init; }

    public int EffectiveKeyVersion => KeyVersion > 0 ? KeyVersion : Version;
}
