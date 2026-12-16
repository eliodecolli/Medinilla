using Google.Protobuf;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing;

public class RedisOutboundCallQueueShould
{
    private const string CHARGER = "CHARGER-A";
    private const string OTHER_CHARGER = "CHARGER-B";
    private const string MESSAGE = "m-1";
    private const string ACTION = "Reset";

    private static readonly string OutQueue = RedisOcppKeys.OutboundQueue(CHARGER);
    private static readonly string OtherQueue = RedisOcppKeys.OutboundQueue(OTHER_CHARGER);

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<IServer> _serverMock = new();
    private readonly Mock<ITransaction> _transactionMock = new();
    private readonly Mock<ILogger<RedisOutboundCallQueue>> _loggerMock = new();

    public RedisOutboundCallQueueShould()
    {
        _dbMock
            .Setup(db => db.CreateTransaction(It.IsAny<object>()))
            .Returns(_transactionMock.Object);

        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);
    }

    private RedisOutboundCallQueue CreateQueue() => new(_dbMock.Object, _serverMock.Object, _loggerMock.Object);

    private static byte[] Serialize(string messageId, string action, byte[] payload)
        => new QueuedOutboundCall
        {
            MessageId = messageId,
            Action = action,
            Payload = ByteString.CopyFrom(payload),
        }.ToByteArray();

    [Fact]
    public async Task EnqueueBothPushesInOneUnconditionalTransaction()
    {
        var payload = new byte[] { 7, 8, 9 };

        await CreateQueue().EnqueueAsync(CHARGER, new OutboundCall(MESSAGE, ACTION, payload));

        _transactionMock.Verify(
            t => t.ListRightPushAsync(
                OutQueue,
                It.Is<RedisValue>(v => QueuedOutboundCall.Parser.ParseFrom((byte[])v!).MessageId == MESSAGE),
                It.IsAny<When>(), It.IsAny<CommandFlags>()),
            Times.Once);
        _transactionMock.Verify(
            t => t.ListRightPushAsync(RedisOcppKeys.ReadyQueue, CHARGER, It.IsAny<When>(), It.IsAny<CommandFlags>()),
            Times.Once);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Never);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ReturnTheDequeuedCall()
    {
        var payload = new byte[] { 1, 2, 3 };
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(Serialize(MESSAGE, ACTION, payload));

        var call = await CreateQueue().TryDequeueAsync(CHARGER);

        Assert.NotNull(call);
        Assert.Equal(MESSAGE, call!.MessageId);
        Assert.Equal(ACTION, call.Action);
        Assert.Equal(payload, call.Payload);
    }

    [Fact]
    public async Task ReturnNullWhenTheQueueIsEmpty()
    {
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);

        Assert.Null(await CreateQueue().TryDequeueAsync(CHARGER));
    }

    [Fact]
    public async Task DropAndLogACorruptItem()
    {
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(new byte[] { 0xFF, 0xFF, 0xFF });

        Assert.Null(await CreateQueue().TryDequeueAsync(CHARGER));

        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((_, _) => true),
                It.IsAny<InvalidProtocolBufferException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task RequeueFrontReserializesTheCallEquivalently()
    {
        var payload = new byte[] { 4, 5, 6 };
        var call = new OutboundCall(MESSAGE, ACTION, payload);
        RedisValue pushed = RedisValue.Null;

        _dbMock
            .Setup(db => db.ListLeftPushAsync(OutQueue, It.IsAny<RedisValue>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .Callback<RedisKey, RedisValue, When, CommandFlags>((_, value, _, _) => pushed = value)
            .ReturnsAsync(1);

        await CreateQueue().RequeueFrontAsync(CHARGER, call);

        var requeued = QueuedOutboundCall.Parser.ParseFrom((byte[])pushed!);
        Assert.Equal(MESSAGE, requeued.MessageId);
        Assert.Equal(ACTION, requeued.Action);
        Assert.Equal(payload, requeued.Payload.ToByteArray());
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task ReportWhetherTheQueueHasItems(long length, bool expected)
    {
        _dbMock
            .Setup(db => db.ListLengthAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(length);

        Assert.Equal(expected, await CreateQueue().HasPendingAsync(CHARGER));
    }

    [Fact]
    public async Task PushTheChargerOntoTheReadyQueue()
    {
        await CreateQueue().SignalReadyAsync(CHARGER);

        _dbMock.Verify(
            db => db.ListRightPushAsync(RedisOcppKeys.ReadyQueue, CHARGER, It.IsAny<When>(), It.IsAny<CommandFlags>()),
            Times.Once);
    }

    [Fact]
    public async Task ListPendingChargersAndSkipEmptyAndReadyQueues()
    {
        var stranded = new RedisKey(OutQueue);
        var empty = new RedisKey(RedisOcppKeys.OutboundQueue("CHARGER-EMPTY"));
        var active = new RedisKey(OtherQueue);
        var ready = new RedisKey(RedisOcppKeys.ReadyQueue);

        _serverMock
            .Setup(s => s.KeysAsync(It.IsAny<int>(), It.IsAny<RedisValue>(), It.IsAny<int>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CommandFlags>()))
            .Returns(Keys(stranded, empty, active, ready));
        _dbMock
            .Setup(db => db.ListLengthAsync(stranded, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);
        _dbMock
            .Setup(db => db.ListLengthAsync(empty, It.IsAny<CommandFlags>()))
            .ReturnsAsync(0);
        _dbMock
            .Setup(db => db.ListLengthAsync(active, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);
        _dbMock
            .Setup(db => db.ListLengthAsync(ready, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);

        var results = new List<string>();
        await foreach (var charger in CreateQueue().ListPendingChargersAsync())
        {
            results.Add(charger);
        }

        Assert.Equal([CHARGER, OTHER_CHARGER], results);
        _dbMock.Verify(db => db.ListLengthAsync(ready, It.IsAny<CommandFlags>()), Times.Never);
    }

    private static async IAsyncEnumerable<RedisKey> Keys(params RedisKey[] keys)
    {
        foreach (var key in keys)
        {
            yield return key;
            await Task.CompletedTask;
        }
    }
}
