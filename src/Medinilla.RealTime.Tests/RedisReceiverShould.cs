using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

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
}
