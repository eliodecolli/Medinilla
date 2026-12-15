using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Sequencing;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Tests.Sequencing.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
public class RedisCallStateStoreContractShould : CallStateStoreContract
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    private readonly ConnectionMultiplexer? _mux;
    private readonly IDatabase? _db;
    private readonly IServer? _server;

    public RedisCallStateStoreContractShould()
    {
        if (string.IsNullOrWhiteSpace(RedisUri))
        {
            return;
        }

        _mux = ConnectionMultiplexer.Connect(RedisUri!);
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
