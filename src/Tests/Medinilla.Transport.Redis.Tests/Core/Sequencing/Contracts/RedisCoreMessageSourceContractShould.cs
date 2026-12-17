using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
[Collection("RedisWorkQueues")]
public class RedisCoreMessageSourceContractShould : CoreMessageSourceContract
{
    private readonly ConnectionMultiplexer? _commandMux;
    private readonly ConnectionMultiplexer? _receiveMux;
    private readonly IDatabase? _db;

    public RedisCoreMessageSourceContractShould()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri))
        {
            return;
        }

        _commandMux = ConnectionMultiplexer.Connect(redisUri);
        _receiveMux = ConnectionMultiplexer.Connect(redisUri);
        _db = _commandMux.GetDatabase();
    }

    protected override Task<IMessagePublisher?> CreatePublisherAsync()
        => Task.FromResult<IMessagePublisher?>(
            _commandMux is null ? null : new RedisSender(_commandMux));

    internal override Task<ICoreMessageSource?> CreateSourceAsync(string workQueue)
    {
        if (_receiveMux is null)
        {
            return Task.FromResult<ICoreMessageSource?>(null);
        }

        ICoreMessageSource source = new RedisCoreMessageSource(
            new RedisReceiver(_receiveMux, NullLogger<IReceiver>.Instance),
            new RedisTransportOptions { WorkQueue = workQueue });
        return Task.FromResult<ICoreMessageSource?>(source);
    }

    protected override async Task CleanupAsync(IReadOnlyCollection<string> workQueues)
    {
        if (_db is null)
        {
            return;
        }

        foreach (var queue in workQueues)
        {
            await _db.KeyDeleteAsync(queue);
        }
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _commandMux?.Dispose();
        _receiveMux?.Dispose();
    }
}
