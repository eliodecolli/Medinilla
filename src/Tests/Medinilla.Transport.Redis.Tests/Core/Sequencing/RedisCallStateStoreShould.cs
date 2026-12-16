using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using Moq;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing;

public class RedisCallStateStoreShould
{
    private const string CHARGER = "CHARGER-A";
    private const string CONN = "conn-1";
    private const string MESSAGE = "m-1";
    private const string REPLACEMENT = "m-2";

    private static readonly string ActiveIn = RedisOcppKeys.ActiveKey(CallDirection.Inbound, CHARGER);
    private static readonly string ActiveOut = RedisOcppKeys.ActiveKey(CallDirection.Outbound, CHARGER);
    private static readonly TimeSpan Ttl = OcppSequencing.ActiveKeyTtl;

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<IServer> _serverMock = new();
    private readonly Mock<ITransaction> _transactionMock = new();

    public RedisCallStateStoreShould()
    {
        _dbMock
            .Setup(db => db.CreateTransaction(It.IsAny<object>()))
            .Returns(_transactionMock.Object);

        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);
    }

    private RedisCallStateStore CreateStore() => new(_dbMock.Object, _serverMock.Object);

    [Fact]
    public async Task AcquireWithSetNxAndTtl()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveIn, $"{MESSAGE}|{CONN}", Ttl, When.NotExists))
            .ReturnsAsync(true);

        var acquired = await CreateStore().TryAcquireAsync(
            CallDirection.Inbound, CHARGER, new ActiveCall(MESSAGE, CONN));

        Assert.True(acquired);
        _dbMock.Verify(db => db.StringSetAsync(ActiveIn, $"{MESSAGE}|{CONN}", Ttl, When.NotExists), Times.Once);
    }

    [Fact]
    public async Task ReturnFalseWhenTheKeyIsAlreadyHeld()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(ActiveIn, It.IsAny<RedisValue>(), Ttl, When.NotExists))
            .ReturnsAsync(false);

        Assert.False(await CreateStore().TryAcquireAsync(
            CallDirection.Inbound, CHARGER, new ActiveCall(MESSAGE, CONN)));
    }

    [Fact]
    public async Task ReplaceOnlyWhenTheExpectedValueIsHeldAndResetTheTtl()
    {
        var replaced = await CreateStore().TryReplaceAsync(
            CallDirection.Outbound,
            CHARGER,
            new ActiveCall(MESSAGE, CONN),
            new ActiveCall(REPLACEMENT, CONN));

        Assert.True(replaced);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _transactionMock.Verify(t => t.StringSetAsync(ActiveOut, $"{REPLACEMENT}|{CONN}", Ttl), Times.Once);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ReturnFalseWhenTheReplaceLosesTheRace()
    {
        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(false);

        Assert.False(await CreateStore().TryReplaceAsync(
            CallDirection.Outbound,
            CHARGER,
            new ActiveCall(MESSAGE, CONN),
            new ActiveCall(REPLACEMENT, CONN)));
    }

    [Fact]
    public async Task ReadBackAnActiveCall()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(ActiveOut, It.IsAny<CommandFlags>()))
            .ReturnsAsync($"{MESSAGE}|{CONN}");

        var active = await CreateStore().GetAsync(CallDirection.Outbound, CHARGER);

        Assert.Equal(new ActiveCall(MESSAGE, CONN), active);
    }

    [Fact]
    public async Task ReturnNullWhenNoActiveCallExists()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(ActiveOut, It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);

        Assert.Null(await CreateStore().GetAsync(CallDirection.Outbound, CHARGER));
    }

    [Fact]
    public async Task ClearTheKeyOnlyWhenTheValueMatches()
    {
        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(false);

        var cleared = await CreateStore().TryReleaseAsync(
            CallDirection.Outbound, CHARGER, new ActiveCall(MESSAGE, CONN));

        Assert.False(cleared);
        _transactionMock.Verify(t => t.AddCondition(It.IsAny<Condition>()), Times.Once);
        _transactionMock.Verify(t => t.KeyDeleteAsync(ActiveOut, It.IsAny<CommandFlags>()), Times.Once);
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
        await foreach (var result in CreateStore().ListAsync(CallDirection.Inbound))
        {
            results.Add(result);
        }

        var scanned = Assert.Single(results);
        Assert.Equal(CHARGER, scanned.ChargerId);
        Assert.Equal(new ActiveCall(MESSAGE, CONN), scanned.Call);
        Assert.Equal(TimeSpan.FromSeconds(60), scanned.Age);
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
