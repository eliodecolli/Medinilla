using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using ProtoCredentialRecord = Medinilla.Transport.Redis.Comms.ChargerCredentialRecord;

namespace Medinilla.Transport.Redis.Credentials;

internal static class CredentialProto
{
    public static ProtoCredentialRecord ToProto(this ChargerCredentialRecord record) =>
        new()
        {
            Version = record.Version,
            Revoked = record.Revoked,
            Salt = ByteString.CopyFrom(record.Salt ?? []),
            Hash = ByteString.CopyFrom(record.Hash ?? []),
            Iterations = record.Iterations,
            KeyVersion = record.EffectiveKeyVersion,
            PendingKeyVersion = record.PendingKeyVersion ?? 0,
            PendingSalt = ByteString.CopyFrom(record.PendingSalt ?? []),
            PendingHash = ByteString.CopyFrom(record.PendingHash ?? []),
            PendingIterations = record.PendingIterations ?? 0,
        };

    public static ChargerCredentialRecord ToDomain(this ProtoCredentialRecord record)
    {
        var hasPending = record.PendingKeyVersion > 0;
        return new ChargerCredentialRecord(
            record.Version,
            record.Revoked,
            record.Salt?.ToByteArray() ?? [],
            record.Hash?.ToByteArray() ?? [],
            record.Iterations,
            record.KeyVersion > 0 ? record.KeyVersion : record.Version,
            hasPending ? record.PendingKeyVersion : null,
            hasPending ? record.PendingSalt?.ToByteArray() ?? [] : null,
            hasPending ? record.PendingHash?.ToByteArray() ?? [] : null,
            hasPending ? record.PendingIterations : null);
    }
}
