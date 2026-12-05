using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;
using System.Diagnostics;

namespace Medinilla.RealTime.Tests;

public class RedisReceiverShould
{
    private const string QUEUE_A = "medinilla.core.request";
    private const string QUEUE_B = "medinilla.ocpp.ready";

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<ILogger<IReceiver>> _loggerMock = new();

    private RedisReceiver CreateReceiver() => new(_dbMock.Object, _loggerMock.Object);

    [Fact]
    public async Task ReturnTheWinningQueueAndPayload()
    {
        var payload = new byte[] { 1, 2, 3 };
        object[]? sent = null;

        _dbMock
            .Setup(db => db.ExecuteAsync("BLPOP", It.IsAny<object[]>()))
            .Callback<string, object[]>((_, args) => sent = args)
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { QUEUE_B, payload }));

        var message = await CreateReceiver().ReceiveAnyAsync([QUEUE_A, QUEUE_B]);

        Assert.NotNull(message);
        Assert.Equal(QUEUE_B, message!.Queue);
        Assert.Equal(payload, message.Payload);
        Assert.Equal(new object[] { QUEUE_A, QUEUE_B, "3" }, sent);
    }

    [Fact]
    public async Task ReturnNullWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Null(await CreateReceiver().ReceiveAnyAsync([QUEUE_A], cts.Token));
    }

    [Fact]
    public async Task RetryAfterAnErrorAndReturnTheMessage()
    {
        var payload = new byte[] { 1, 2, 3 };

        _dbMock
            .SetupSequence(db => db.ExecuteAsync("BLPOP", It.IsAny<object[]>()))
            .ThrowsAsync(new InvalidOperationException("redis down"))
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { QUEUE_B, payload }));

        var message = await CreateReceiver().ReceiveAnyAsync([QUEUE_A, QUEUE_B]);

        Assert.NotNull(message);
        Assert.Equal(QUEUE_B, message!.Queue);
        Assert.Equal(payload, message.Payload);
    }

    [Fact]
    public async Task RetryAfterAnErrorAndReturnThePayloadOnASingleQueue()
    {
        var payload = new byte[] { 4, 5, 6 };

        _dbMock
            .SetupSequence(db => db.ExecuteAsync("BLPOP", It.IsAny<object[]>()))
            .ThrowsAsync(new InvalidOperationException("redis down"))
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { QUEUE_A, payload }));

        var received = await CreateReceiver().ReceiveAsync(QUEUE_A);

        Assert.Equal(payload, received);
    }

    [Fact]
    public async Task ReturnNullPromptlyWhenCancelledDuringBackoff()
    {
        _dbMock
            .Setup(db => db.ExecuteAsync("BLPOP", It.IsAny<object[]>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        var stopwatch = Stopwatch.StartNew();

        var message = await CreateReceiver().ReceiveAnyAsync([QUEUE_A], cts.Token);

        stopwatch.Stop();
        Assert.Null(message);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Took {stopwatch.Elapsed}.");
    }
}
