using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Credentials;
using ProtoCredentialRecord = Medinilla.Transport.Redis.Comms.ChargerCredentialRecord;

namespace Medinilla.Transport.Redis.Tests.Credentials;

public class CredentialProtoShould
{
    [Fact]
    public void RoundTripCarriesTheKeyVersionAndPendingKey()
    {
        var record = new ChargerCredentialRecord(
            Version: 3,
            Revoked: false,
            Salt: [1, 2],
            Hash: [3, 4],
            Iterations: 100,
            KeyVersion: 2,
            PendingKeyVersion: 3,
            PendingSalt: [5, 6],
            PendingHash: [7, 8],
            PendingIterations: 200);

        var copy = record.ToProto().ToDomain();

        Assert.Equal(3, copy.Version);
        Assert.Equal(2, copy.KeyVersion);
        Assert.Equal(3, copy.PendingKeyVersion);
        Assert.Equal([5, 6], copy.PendingSalt);
        Assert.Equal([7, 8], copy.PendingHash);
        Assert.Equal(200, copy.PendingIterations);
    }

    [Fact]
    public void TreatACachedRecordWithoutKeyVersionAsTheVersion()
    {
        var proto = new ProtoCredentialRecord
        {
            Version = 5,
            Revoked = false,
            Salt = Google.Protobuf.ByteString.CopyFrom([1]),
            Hash = Google.Protobuf.ByteString.CopyFrom([2]),
            Iterations = 10,
        };

        var record = proto.ToDomain();

        Assert.Equal(5, record.KeyVersion);
        Assert.Equal(5, record.EffectiveKeyVersion);
        Assert.Null(record.PendingKeyVersion);
    }
}
