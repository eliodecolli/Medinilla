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

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            DefaultIterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return new ChargerCredentialRecord(version, false, salt, hash, DefaultIterations);
    }

    public static bool Verify(ChargerCredentialRecord record, byte[] password)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(password);

        if (record.Revoked
            || record.Salt is null
            || record.Salt.Length == 0
            || record.Hash is null
            || record.Hash.Length == 0
            || record.Iterations <= 0)
        {
            return false;
        }

        var candidate = Rfc2898DeriveBytes.Pbkdf2(
            password,
            record.Salt,
            record.Iterations,
            HashAlgorithmName.SHA256,
            record.Hash.Length);

        return CryptographicOperations.FixedTimeEquals(candidate, record.Hash);
    }
}
