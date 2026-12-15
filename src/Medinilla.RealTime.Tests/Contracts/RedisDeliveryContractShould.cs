using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Medinilla.RealTime.Tests.Contracts;

// Real Redis only. Every inherited test returns early when MEDINILLA_REDIS_TEST_URI is unset.
public class RedisDeliveryContractShould : DeliveryContract
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    private readonly ConnectionMultiplexer? _publishMux;
    private readonly ConnectionMultiplexer? _receiveMux;

    public RedisDeliveryContractShould()
    {
        if (string.IsNullOrWhiteSpace(RedisUri))
        {
            return;
        }

        _publishMux = ConnectionMultiplexer.Connect(RedisUri!);
        _receiveMux = ConnectionMultiplexer.Connect(RedisUri!);
    }

    protected override Task<IMessagePublisher?> CreatePublisherAsync()
        => Task.FromResult<IMessagePublisher?>(
            _publishMux is null ? null : new RedisSender(_publishMux));

    protected override Task<ISubscriptionReceiver?> CreateReceiverAsync()
        => Task.FromResult<ISubscriptionReceiver?>(
            _receiveMux is null
                ? null
                : new RedisSubscriptionReceiver(
                    new RedisReceiver(_receiveMux, NullLogger<IReceiver>.Instance),
                    NullLogger<RedisSubscriptionReceiver>.Instance));

    protected override async Task CleanupAsync(IReadOnlyCollection<string> channels)
    {
        if (_publishMux is null)
        {
            return;
        }

        var db = _publishMux.GetDatabase();
        foreach (var channel in channels)
        {
            await db.KeyDeleteAsync(channel);
        }
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _publishMux?.Dispose();
        _receiveMux?.Dispose();
    }
}
