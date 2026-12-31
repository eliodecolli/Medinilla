using Medinilla.Transport.Redis.Messaging;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;
using System.Diagnostics;

namespace Medinilla.Transport.Redis.Tests.Messaging;

public class RedisReceiverShould
{
    private const string QUEUE = "medinilla.core.request";

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<ILogger<IReceiver>> _loggerMock = new();

    private RedisReceiver CreateReceiver() => new(_dbMock.Object, _loggerMock.Object);

    [Fact]
    public async Task ReturnThePayloadAndBlockOnTheQueue()
    {
        var payload = new byte[] { 1, 2, 3 };
        object[]? sent = null;

        _dbMock
            .Setup(db => db.ExecuteAsync("BLPOP", It.IsAny<object[]>()))
            .Callback<string, object[]>((_, args) => sent = args)
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { QUEUE, payload }));

        var received = await CreateReceiver().ReceiveAsync(QUEUE);

        Assert.Equal(payload, received);
        Assert.Equal(new object[] { QUEUE, "3" }, sent);
    }

    [Fact]
    public async Task ReturnNullWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Null(await CreateReceiver().ReceiveAsync(QUEUE, cts.Token));
    }

    [Fact]
    public async Task RetryAfterAnErrorAndReturnThePayload()
    {
        var payload = new byte[] { 4, 5, 6 };

        _dbMock
            .SetupSequence(db => db.ExecuteAsync("BLPOP", It.IsAny<object[]>()))
            .ThrowsAsync(new InvalidOperationException("redis down"))
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { QUEUE, payload }));

        var received = await CreateReceiver().ReceiveAsync(QUEUE);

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

        var received = await CreateReceiver().ReceiveAsync(QUEUE, cts.Token);

        stopwatch.Stop();
        Assert.Null(received);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Took {stopwatch.Elapsed}.");
    }
}
