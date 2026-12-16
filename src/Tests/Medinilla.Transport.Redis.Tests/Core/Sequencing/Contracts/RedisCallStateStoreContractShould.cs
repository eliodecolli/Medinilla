using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
public class RedisCallStateStoreContractShould : CallStateStoreContract
{
    private readonly ConnectionMultiplexer? _mux;
    private readonly IDatabase? _db;
    private readonly IServer? _server;

    public RedisCallStateStoreContractShould()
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

    protected override Task<ICallStateStore?> CreateStoreAsync()
        => Task.FromResult<ICallStateStore?>(
            _db is null || _server is null ? null : new RedisCallStateStore(_db, _server));

    protected override async Task CleanupAsync(IReadOnlyCollection<string> chargerIds)
    {
        if (_db is null)
        {
            return;
        }

        foreach (var chargerId in chargerIds)
        {
            await _db.KeyDeleteAsync(RedisOcppKeys.ActiveKey(CallDirection.Inbound, chargerId));
            await _db.KeyDeleteAsync(RedisOcppKeys.ActiveKey(CallDirection.Outbound, chargerId));
        }
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _mux?.Dispose();
    }
}
