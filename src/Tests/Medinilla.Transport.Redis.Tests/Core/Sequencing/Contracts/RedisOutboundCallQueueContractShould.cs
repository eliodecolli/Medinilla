using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
[Collection("RedisReadyList")]
public class RedisOutboundCallQueueContractShould : OutboundCallQueueContract
{
    private readonly ConnectionMultiplexer? _mux;
    private readonly IDatabase? _db;
    private readonly IServer? _server;

    public RedisOutboundCallQueueContractShould()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri))
        {
            return;
        }

        _mux = ConnectionMultiplexer.Connect(redisUri);
        _db = _mux.GetDatabase();
        _server = _mux.GetServer(_mux.GetEndPoints()[0]);
    }

    protected override Task<IOutboundCallQueue?> CreateQueueAsync()
        => Task.FromResult<IOutboundCallQueue?>(
            _db is null || _server is null
                ? null
                : new RedisOutboundCallQueue(
                    _db, _server, NullLogger<RedisOutboundCallQueue>.Instance));

    protected override async Task<IReadOnlyList<string>> DrainReadySignalsAsync(
        IReadOnlyCollection<string> chargerIds)
    {
        if (_db is null)
        {
            return [];
        }

        var wanted = chargerIds.ToHashSet(StringComparer.Ordinal);
        var found = new List<string>();

        // Read the shared list and remove only our own charger ids, so other tests
        // keep their entries.
        var entries = await _db.ListRangeAsync(RedisOcppKeys.ReadyQueue);
        foreach (var entry in entries)
        {
            var chargerId = entry.ToString();
            if (!wanted.Contains(chargerId))
            {
                continue;
            }

            found.Add(chargerId);
            await _db.ListRemoveAsync(RedisOcppKeys.ReadyQueue, entry, 1);
        }

        return found;
    }

    protected override async Task CleanupAsync(IReadOnlyCollection<string> chargerIds)
    {
        if (_db is null)
        {
            return;
        }

        foreach (var chargerId in chargerIds)
        {
            await _db.KeyDeleteAsync(RedisOcppKeys.OutboundQueue(chargerId));
            await _db.ListRemoveAsync(RedisOcppKeys.ReadyQueue, chargerId, 0);
        }
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _mux?.Dispose();
    }
}
