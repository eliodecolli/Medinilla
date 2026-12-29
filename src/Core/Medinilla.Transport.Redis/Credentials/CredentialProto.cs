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
        };

    public static ChargerCredentialRecord ToDomain(this ProtoCredentialRecord record) =>
        new(
            record.Version,
            record.Revoked,
            record.Salt?.ToByteArray() ?? [],
            record.Hash?.ToByteArray() ?? [],
            record.Iterations);
}
