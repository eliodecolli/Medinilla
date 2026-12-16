using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
[Collection("RedisReadyList")]
public class RedisCoreMessageSourceContractShould : CoreMessageSourceContract
{
    private readonly ConnectionMultiplexer? _commandMux;
    private readonly ConnectionMultiplexer? _receiveMux;
    private readonly IDatabase? _db;
    private readonly IServer? _server;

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
        _server = _commandMux.GetServer(_commandMux.GetEndPoints()[0]);
    }

    protected override Task<IMessagePublisher?> CreatePublisherAsync()
        => Task.FromResult<IMessagePublisher?>(
            _commandMux is null ? null : new RedisSender(_commandMux));

    protected override Task<IOutboundCallQueue?> CreateQueueAsync()
        => Task.FromResult<IOutboundCallQueue?>(
            _db is null || _server is null
                ? null
                : new RedisOutboundCallQueue(
                    _db, _server, NullLogger<RedisOutboundCallQueue>.Instance));

    internal override Task<ICoreMessageSource?> CreateSourceAsync(string ingressChannel)
    {
        if (_receiveMux is null)
        {
            return Task.FromResult<ICoreMessageSource?>(null);
        }

        ICoreMessageSource source = new RedisCoreMessageSource(
            new RedisReceiver(_receiveMux, NullLogger<IReceiver>.Instance),
            new RedisTransportOptions { IngressChannel = ingressChannel });
        return Task.FromResult<ICoreMessageSource?>(source);
    }

    protected override async Task PutBackForeignReadySignalAsync(string chargerId)
    {
        if (_db is null)
        {
            return;
        }

        await _db.ListRightPushAsync(RedisOcppKeys.ReadyQueue, chargerId);
    }

    protected override async Task CleanupAsync(
        IReadOnlyCollection<string> ingressChannels,
        IReadOnlyCollection<string> chargerIds)
    {
        if (_db is null)
        {
            return;
        }

        foreach (var channel in ingressChannels)
        {
            await _db.KeyDeleteAsync(channel);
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
        _commandMux?.Dispose();
        _receiveMux?.Dispose();
    }
}
