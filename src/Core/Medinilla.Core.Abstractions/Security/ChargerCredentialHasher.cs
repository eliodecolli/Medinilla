using System.Security.Cryptography;

namespace Medinilla.Core.Abstractions.Security;

public static class ChargerCredentialHasher
{
    public const int SaltSize = 16;
    public const int HashSize = 32;
    public const int DefaultIterations = 100_000;

    public static ChargerCredentialRecord Create(byte[] password, int version = 1)
    {
        ArgumentNullException.ThrowIfNull(password);

        var (salt, hash) = Hash(password);
        return new ChargerCredentialRecord(
            version,
            false,
            salt,
            hash,
            DefaultIterations,
            version);
    }

    public static bool Verify(ChargerCredentialRecord record, byte[] password)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(password);

        if (record.Revoked)
        {
            return false;
        }

        return VerifyHash(record.Salt, record.Hash, record.Iterations, password);
    }

    public static bool VerifyPending(ChargerCredentialRecord record, byte[] password)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(password);

        if (record.Revoked
            || record.PendingKeyVersion is null
            || record.PendingSalt is null
            || record.PendingHash is null
            || record.PendingIterations is null)
        {
            return false;
        }

        return VerifyHash(
            record.PendingSalt,
            record.PendingHash,
            record.PendingIterations.Value,
            password);
    }

    private static (byte[] Salt, byte[] Hash) Hash(byte[] password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            DefaultIterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return (salt, hash);
    }

    private static bool VerifyHash(byte[]? salt, byte[]? hash, int iterations, byte[] password)
    {
        if (salt is null
            || salt.Length == 0
            || hash is null
            || hash.Length == 0
            || iterations <= 0)
        {
            return false;
        }

        var candidate = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            hash.Length);

        return CryptographicOperations.FixedTimeEquals(candidate, hash);
    }
}
