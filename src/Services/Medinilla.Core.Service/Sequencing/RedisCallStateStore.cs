using Medinilla.Core.Abstractions.Sequencing;
using StackExchange.Redis;
using System.Runtime.CompilerServices;

namespace Medinilla.Core.Service.Sequencing;

internal sealed class RedisCallStateStore : ICallStateStore
{
    private readonly IDatabase _db;
    private readonly IServer _server;

    public RedisCallStateStore(ConnectionMultiplexer producerMux)
        : this(producerMux.GetDatabase(), producerMux.GetServer(producerMux.GetEndPoints()[0]))
    {
    }

    internal RedisCallStateStore(IDatabase db, IServer server)
    {
        _db = db;
        _server = server;
    }

    public Task<bool> TryAcquireAsync(CallDirection direction, string chargerId, ActiveCall call, CancellationToken ct = default)
        => _db
            .StringSetAsync(
                RedisOcppKeys.ActiveKey(direction, chargerId),
                Format(call),
                OcppSequencing.ActiveKeyTtl,
                When.NotExists)
            .WaitAsync(ct);

    public async Task<bool> TryReplaceAsync(CallDirection direction, string chargerId, ActiveCall expected, ActiveCall replacement, CancellationToken ct = default)
    {
        var activeKey = RedisOcppKeys.ActiveKey(direction, chargerId);

        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(activeKey, Format(expected)));
        _ = transaction.StringSetAsync(activeKey, Format(replacement), OcppSequencing.ActiveKeyTtl);

        return await transaction.ExecuteAsync().WaitAsync(ct);
    }

    public async Task<ActiveCall?> GetAsync(CallDirection direction, string chargerId, CancellationToken ct = default)
    {
        var value = await _db
            .StringGetAsync(RedisOcppKeys.ActiveKey(direction, chargerId))
            .WaitAsync(ct);

        return value.IsNull ? null : Parse(value.ToString());
    }

    public async Task<bool> TryReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default)
    {
        var activeKey = RedisOcppKeys.ActiveKey(direction, chargerId);

        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(activeKey, Format(expected)));
        _ = transaction.KeyDeleteAsync(activeKey);

        return await transaction.ExecuteAsync().WaitAsync(ct);
    }

    public async IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ListAsync(
        CallDirection direction,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var prefix = RedisOcppKeys.ActiveKey(direction, "");
        var pattern = $"{prefix}*";

        await foreach (var key in _server.KeysAsync(database: _db.Database, pattern: pattern).WithCancellation(ct))
        {
            var name = key.ToString();
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var value = await _db.StringGetAsync(key).WaitAsync(ct);
            var ttl = await _db.KeyTimeToLiveAsync(key).WaitAsync(ct);

            if (value.IsNull || ttl is null)
            {
                continue;
            }

            yield return (name[prefix.Length..], Parse(value.ToString()), OcppSequencing.ActiveKeyTtl - ttl.Value);
        }
    }

    private static string Format(ActiveCall call) => $"{call.MessageId}|{call.ConnectionId}";

    private static ActiveCall Parse(string value)
    {
        // The connection id is a Guid with no pipe, so split at the last one.
        var separator = value.LastIndexOf('|');
        return separator < 0
            ? new ActiveCall(value, string.Empty)
            : new ActiveCall(value[..separator], value[(separator + 1)..]);
    }
}
