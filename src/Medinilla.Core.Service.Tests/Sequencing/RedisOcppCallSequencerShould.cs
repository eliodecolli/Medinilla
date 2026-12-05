using Google.Protobuf;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.SharedContracts.Comms;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Tests.Sequencing;

public class RedisOcppCallSequencerShould
{
    private const string CHARGER = "CHARGER-A";
    private const string CONN = "conn-1";
    private const string MESSAGE = "m-1";

    private static readonly string ActiveIn = OcppSequencing.ActiveKey(CallDirection.Inbound, CHARGER);
    private static readonly string ActiveOut = OcppSequencing.ActiveKey(CallDirection.Outbound, CHARGER);
    private static readonly string OutQueue = OcppSequencing.OutboundQueue(CHARGER);
    private static readonly TimeSpan Ttl = OcppSequencing.ActiveKeyTtl;

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<IServer> _serverMock = new();
    private readonly Mock<ITransaction> _transactionMock = new();
    private readonly Mock<ILogger<RedisOcppCallSequencer>> _loggerMock = new();

    public RedisOcppCallSequencerShould()
    {
        _dbMock
            .Setup(db => db.CreateTransaction(It.IsAny<object>()))
            .Returns(_transactionMock.Object);

        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);
    }

    private RedisOcppCallSequencer CreateSequencer() => new(_dbMock.Object, _serverMock.Object, _loggerMock.Object);

    private static byte[] Serialize(string messageId, string action, byte[] payload)
        => new QueuedOutboundCall
        {
            MessageId = messageId,
            Action = action,
            Payload = ByteString.CopyFrom(payload),
        }.ToByteArray();

    [Fact]
    public async Task ActivateInboundWithSetNxAndTtl()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveIn, $"{MESSAGE}|{CONN}", Ttl, When.NotExists))
            .ReturnsAsync(true);

        var activated = await CreateSequencer().TryActivateInboundAsync(CHARGER, new ActiveCall(MESSAGE, CONN));

        Assert.True(activated);
        _dbMock.Verify(db => db.StringSetAsync(ActiveIn, $"{MESSAGE}|{CONN}", Ttl, When.NotExists), Times.Once);
    }

    [Fact]
    public async Task ReturnFalseWhenTheInboundKeyIsAlreadyHeld()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveIn, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(false);

        Assert.False(await CreateSequencer().TryActivateInboundAsync(CHARGER, new ActiveCall(MESSAGE, CONN)));
    }

    [Fact]
    public async Task EnqueueBothPushesInOneUnconditionalTransaction()
    {
        var payload = new byte[] { 7, 8, 9 };

        await CreateSequencer().EnqueueOutboundAsync(CHARGER, new OutboundCall(MESSAGE, "Reset", payload));

        _transactionMock.Verify(
            t => t.ListRightPushAsync(
                OutQueue,
                It.Is<RedisValue>(v => QueuedOutboundCall.Parser.ParseFrom((byte[])v!).MessageId == MESSAGE),
                It.IsAny<When>(), It.IsAny<CommandFlags>()),
            Times.Once);
        _transactionMock.Verify(
            t => t.ListRightPushAsync(OcppSequencing.ReadyQueue, CHARGER, It.IsAny<When>(), It.IsAny<CommandFlags>()),
            Times.Once);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Never);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ReturnNullWhenTheOutboundClaimFails()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveOut, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(false);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));
        _dbMock.Verify(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task ReturnThePoppedCallAndSwapTheClaim()
    {
        var payload = new byte[] { 1, 2, 3 };

        _dbMock
            .Setup(db => db.StringSetAsync(ActiveOut, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(true);
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(Serialize(MESSAGE, "Reset", payload));

        var call = await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN);

        Assert.NotNull(call);
        Assert.Equal(MESSAGE, call!.MessageId);
        Assert.Equal("Reset", call.Action);
        Assert.Equal(payload, call.Payload);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _transactionMock.Verify(t => t.StringSetAsync(ActiveOut, $"{MESSAGE}|{CONN}", Ttl), Times.Once);
    }

    [Fact]
    public async Task ReleaseThePlaceholderWhenTheListIsEmpty()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveOut, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(true);
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);
        _dbMock
            .Setup(db => db.ListLengthAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _transactionMock.Verify(t => t.KeyDeleteAsync(ActiveOut, It.IsAny<CommandFlags>()), Times.Once);
        _dbMock.Verify(db => db.ListRightPushAsync(OcppSequencing.ReadyQueue, CHARGER, It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task DropACorruptItemReleaseThePlaceholderAndReSignalReady()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveOut, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(true);
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(new byte[] { 0xFF, 0xFF, 0xFF });
        _dbMock
            .Setup(db => db.ListLengthAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _transactionMock.Verify(t => t.KeyDeleteAsync(ActiveOut, It.IsAny<CommandFlags>()), Times.Once);
        _dbMock.Verify(db => db.ListRightPushAsync(
            OcppSequencing.ReadyQueue,
            CHARGER,
            It.IsAny<When>(),
            It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task PutTheCallBackWhenTheClaimSwapLosesTheRace()
    {
        var raw = Serialize(MESSAGE, "Reset", [1]);

        _dbMock
            .Setup(db => db.StringSetAsync(ActiveOut, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(true);
        _dbMock
            .Setup(db => db.ListLeftPopAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(raw);
        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(false);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));
        _dbMock.Verify(db => db.ListLeftPushAsync(OutQueue, raw, It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ReadBackAnActiveCall()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(ActiveOut, It.IsAny<CommandFlags>()))
            .ReturnsAsync($"{MESSAGE}|{CONN}");

        var active = await CreateSequencer().GetActiveAsync(CallDirection.Outbound, CHARGER);

        Assert.Equal(new ActiveCall(MESSAGE, CONN), active);
    }

    [Fact]
    public async Task ReturnNullWhenNoActiveCallExists()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(ActiveOut, It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);

        Assert.Null(await CreateSequencer().GetActiveAsync(CallDirection.Outbound, CHARGER));
    }

    [Fact]
    public async Task ClearTheKeyOnlyWhenTheValueMatches()
    {
        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(false);

        var released = await CreateSequencer().ReleaseAsync(
            CallDirection.Outbound, CHARGER, new ActiveCall(MESSAGE, CONN));

        Assert.False(released);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _dbMock.Verify(db => db.ListLengthAsync(OutQueue, It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task ReSignalReadyAfterClearingWhenWorkRemains()
    {
        _dbMock
            .Setup(db => db.ListLengthAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(2);

        var released = await CreateSequencer().ReleaseAsync(
            CallDirection.Outbound, CHARGER, new ActiveCall(MESSAGE, CONN));

        Assert.True(released);
        _dbMock.Verify(db => db.ListRightPushAsync(OcppSequencing.ReadyQueue, CHARGER, It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task NotReSignalReadyWhenTheListIsEmpty()
    {
        _dbMock
            .Setup(db => db.ListLengthAsync(OutQueue, It.IsAny<CommandFlags>()))
            .ReturnsAsync(0);

        Assert.True(await CreateSequencer().ReleaseAsync(
            CallDirection.Outbound, CHARGER, new ActiveCall(MESSAGE, CONN)));

        _dbMock.Verify(db => db.ListRightPushAsync(OcppSequencing.ReadyQueue, It.IsAny<RedisValue>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task NeverCheckTheOutboundListWhenReleasingInbound()
    {
        Assert.True(await CreateSequencer().ReleaseAsync(
            CallDirection.Inbound, CHARGER, new ActiveCall(MESSAGE, CONN)));

        _dbMock.Verify(db => db.ListLengthAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task PushTheChargerOntoTheReadyQueue()
    {
        await CreateSequencer().SignalReadyAsync(CHARGER);

        _dbMock.Verify(db => db.ListRightPushAsync(OcppSequencing.ReadyQueue, CHARGER, It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ScanActiveKeysWithTheirAge()
    {
        var key = new RedisKey(ActiveIn);
        _serverMock
            .Setup(s => s.KeysAsync(It.IsAny<int>(), It.IsAny<RedisValue>(), It.IsAny<int>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CommandFlags>()))
            .Returns(Keys(key));
        _dbMock
            .Setup(db => db.StringGetAsync(key, It.IsAny<CommandFlags>()))
            .ReturnsAsync($"{MESSAGE}|{CONN}");
        _dbMock
            .Setup(db => db.KeyTimeToLiveAsync(key, It.IsAny<CommandFlags>()))
            .ReturnsAsync(TimeSpan.FromSeconds(40));

        var results = new List<(string ChargerId, ActiveCall Call, TimeSpan Age)>();
        await foreach (var result in CreateSequencer().ScanActiveAsync(CallDirection.Inbound))
        {
            results.Add(result);
        }

        var scanned = Assert.Single(results);
        Assert.Equal(CHARGER, scanned.ChargerId);
        Assert.Equal(new ActiveCall(MESSAGE, CONN), scanned.Call);
        Assert.Equal(TimeSpan.FromSeconds(60), scanned.Age);
    }

    [Fact]
    public async Task ScanStrandedOutboundAndSkipTheReadyQueueAndActiveChargers()
    {
        var stranded = new RedisKey(OutQueue);
        var active = new RedisKey(OcppSequencing.OutboundQueue("CHARGER-B"));
        var ready = new RedisKey(OcppSequencing.ReadyQueue);

        _serverMock
            .Setup(s => s.KeysAsync(It.IsAny<int>(), It.IsAny<RedisValue>(), It.IsAny<int>(), It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CommandFlags>()))
            .Returns(Keys(stranded, active, ready));
        _dbMock
            .Setup(db => db.ListLengthAsync(stranded, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);
        _dbMock
            .Setup(db => db.ListLengthAsync(active, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);
        _dbMock
            .Setup(db => db.ListLengthAsync(ready, It.IsAny<CommandFlags>()))
            .ReturnsAsync(1);
        _dbMock
            .Setup(db => db.KeyExistsAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(false);
        _dbMock
            .Setup(db => db.KeyExistsAsync(OcppSequencing.ActiveKey(CallDirection.Outbound, "CHARGER-B"), It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);

        var results = new List<string>();
        await foreach (var charger in CreateSequencer().ScanStrandedOutboundAsync())
        {
            results.Add(charger);
        }

        Assert.Equal([CHARGER], results);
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
