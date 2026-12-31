using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Tests.Core;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using System.Diagnostics;

namespace Medinilla.Transport.Redis.Tests.Messaging;

[Collection("RedisWorkQueues")]
public class RedisReceiverRedisShould : IAsyncLifetime
{
    private readonly ConnectionMultiplexer? _commandMux;
    private readonly ConnectionMultiplexer? _receiveMux;
    private readonly IDatabase? _db;
    private readonly List<string> _workQueues = [];

    public RedisReceiverRedisShould()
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

    private static readonly byte[] Envelope = [0, 1, 2, 127, 128, 254, 255];

    private string NewWorkQueue()
    {
        var queue = $"redis-receiver-{Guid.NewGuid():N}";
        _workQueues.Add(queue);
        return queue;
    }

    [Fact]
    public async Task PublishedEnvelopeComesOutWithTheSameBytes()
    {
        if (_commandMux is null || _receiveMux is null) return;
        var queue = NewWorkQueue();
        using var sender = new RedisSender(_commandMux);
        using var receiver = new RedisReceiver(_receiveMux, NullLogger<IReceiver>.Instance);

        await sender.PublishAsync(queue, Envelope);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!cts.IsCancellationRequested)
        {
            var received = await receiver.ReceiveAsync(queue, cts.Token);
            if (received is not null)
            {
                Assert.Equal(Envelope, received);
                return;
            }
        }

        Assert.Fail("No work queue message arrived within the timeout.");
    }

    [Fact]
    public async Task ReturnsNullOnIdleWithinBackendWaitTime()
    {
        if (_receiveMux is null) return;
        var queue = NewWorkQueue();
        using var receiver = new RedisReceiver(_receiveMux, NullLogger<IReceiver>.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stopwatch = Stopwatch.StartNew();

        while (!cts.IsCancellationRequested)
        {
            var received = await receiver.ReceiveAsync(queue, cts.Token);
            if (received is null)
            {
                stopwatch.Stop();
                Assert.True(
                    stopwatch.Elapsed < TimeSpan.FromSeconds(12),
                    $"Idle receive took {stopwatch.Elapsed}.");
                return;
            }

            Assert.Fail($"Expected no work queue messages, got {received.Length} bytes.");
        }

        Assert.Fail("No idle null was returned within the timeout.");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_db is not null)
        {
            foreach (var queue in _workQueues)
            {
                await _db.KeyDeleteAsync(queue);
            }
        }

        _commandMux?.Dispose();
        _receiveMux?.Dispose();
    }
}
