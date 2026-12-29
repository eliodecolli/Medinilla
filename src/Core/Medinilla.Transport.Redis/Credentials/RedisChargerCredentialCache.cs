using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using StackExchange.Redis;
using System.Globalization;
using ProtoCredentialRecord = Medinilla.Transport.Redis.Comms.ChargerCredentialRecord;

namespace Medinilla.Transport.Redis.Credentials;

internal sealed class RedisChargerCredentialCache : IChargerCredentialCacheReader, IChargerCredentialCacheWriter
{
    private const string WriteScript = """
        local newVersion = tonumber(ARGV[1])
        local current = tonumber(redis.call('HGET', KEYS[1], 'v'))
        if current ~= nil and current > newVersion then
            return 0
        end
        redis.call('HSET', KEYS[1], 'v', ARGV[1], 'r', ARGV[2])
        redis.call('PEXPIRE', KEYS[1], ARGV[3])
        return 1
        """;

    private readonly IDatabase _db;
    private readonly TimeSpan _ttl;

    public RedisChargerCredentialCache(ConnectionMultiplexer producerMux, RedisTransportOptions options)
        : this(producerMux.GetDatabase(), options.CredentialTtl)
    {
    }

    internal RedisChargerCredentialCache(IDatabase db, TimeSpan ttl)
    {
        _db = db;
        _ttl = ttl;
    }

    public async Task<ChargerCredentialRecord?> GetAsync(string chargerId, CancellationToken ct = default)
    {
        var values = await _db.HashGetAsync(
            RedisCredentialKeys.Cache(chargerId),
            [RedisCredentialKeys.VersionField, RedisCredentialKeys.RecordField]).WaitAsync(ct);

        if (values.Length != 2
            || values[0].IsNullOrEmpty
            || values[1].IsNullOrEmpty
            || !int.TryParse(values[0].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        try
        {
            var proto = ProtoCredentialRecord.Parser.ParseFrom((byte[])values[1]!);
            return proto.ToDomain();
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }

    public async Task WriteAsync(
        string chargerId,
        ChargerCredentialRecord record,
        CancellationToken ct = default)
    {
        var ttlMilliseconds = Math.Max(1, (long)_ttl.TotalMilliseconds);
        var payload = record.ToProto().ToByteArray();

        await _db.ScriptEvaluateAsync(
            WriteScript,
            [(RedisKey)RedisCredentialKeys.Cache(chargerId)],
            [
                (RedisValue)record.Version.ToString(CultureInfo.InvariantCulture),
                (RedisValue)payload,
                (RedisValue)ttlMilliseconds,
            ]).WaitAsync(ct);
    }
}
