using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

namespace Medinilla.RealTime.Tests;

public class RedisWebSocketRoutingTableShould
{
    private const string CLIENT_ID = "CHARGER-A";
    private const string QUEUE = "medinilla.ws.deadbeef.response";
    private const string KEY = "medinilla.ws.routing.CHARGER-A";

    private static readonly Guid Conn = Guid.NewGuid();

    private static readonly string StoredValue = $"{QUEUE}|{Conn}";

    private static readonly TimeSpan ExpectedTtl = TimeSpan.FromSeconds(60);

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<ITransaction> _transactionMock = new();
    private readonly Mock<ILogger<RedisWebSocketRoutingTable>> _loggerMock = new();

    public RedisWebSocketRoutingTableShould()
    {
        _dbMock
            .Setup(db => db.StringSetAsync(
                It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(),
                It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);

        _dbMock
            .Setup(db => db.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);

        _dbMock
            .Setup(db => db.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);

        _dbMock
            .Setup(db => db.CreateTransaction(It.IsAny<object>()))
            .Returns(_transactionMock.Object);

        _transactionMock
            .Setup(t => t.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);

        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);
    }

    private RedisWebSocketRoutingTable CreateTable()
        => new(_dbMock.Object, _loggerMock.Object);

    [Fact]
    public async Task SetTheKeyWithTtlOnRegister()
    {
        var table = CreateTable();

        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);

        _dbMock.Verify(db => db.StringSetAsync(
            KEY, StoredValue, ExpectedTtl,
            It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Once);

        await table.UnregisterAsync(CLIENT_ID, Conn);
    }

    [Fact]
    public async Task ExtendTtlOnRefresh()
    {
        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);

        await table.RefreshEntryAsync(CLIENT_ID);

        // Once for the register, once for the refresh — both with the full TTL.
        _dbMock.Verify(db => db.StringSetAsync(
            KEY, StoredValue, ExpectedTtl,
            It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Exactly(2));

        await table.UnregisterAsync(CLIENT_ID, Conn);
    }

    [Fact]
    public async Task IgnoreRefreshForUnknownClient()
    {
        var table = CreateTable();

        await table.RefreshEntryAsync("NEVER-REGISTERED");

        _dbMock.Verify(db => db.StringSetAsync(
            It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(),
            It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task DeleteTheKeyOnUnregister()
    {
        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);

        await table.UnregisterAsync(CLIENT_ID, Conn);

        _transactionMock.Verify(t => t.KeyDeleteAsync(KEY, It.IsAny<CommandFlags>()), Times.Once);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
        _dbMock.Verify(db => db.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task StopRefreshingAfterUnregister()
    {
        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);
        await table.UnregisterAsync(CLIENT_ID, Conn);

        await table.RefreshEntryAsync(CLIENT_ID);

        // Only the original register wrote the key; the entry is gone.
        _dbMock.Verify(db => db.StringSetAsync(
            KEY, StoredValue, ExpectedTtl,
            It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Once);
    }

    // This instance never owned the entry, so the key may belong to another instance.
    [Fact]
    public async Task LeaveTheKeyAloneWhenClientWasNeverRegistered()
    {
        var table = CreateTable();

        await table.UnregisterAsync(CLIENT_ID, Conn);

        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Never);
        _dbMock.Verify(db => db.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()), Times.Never);
        _transactionMock.Verify(t => t.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task ReturnTheQueueAndConnectionForAKnownClient()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(KEY, It.IsAny<CommandFlags>()))
            .ReturnsAsync(StoredValue);

        var table = CreateTable();

        var route = await table.GetRouteAsync(CLIENT_ID);

        Assert.NotNull(route);
        Assert.Equal(QUEUE, route!.Queue);
        Assert.Equal(Conn, route.ConnectionId);
    }

    [Fact]
    public async Task ReturnNullRouteForALegacyQueueOnlyEntry()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(KEY, It.IsAny<CommandFlags>()))
            .ReturnsAsync(QUEUE);

        var table = CreateTable();

        Assert.Null(await table.GetRouteAsync(CLIENT_ID));
    }

    [Fact]
    public async Task ReturnTheRouteForAKnownClient()
    {
        _dbMock
            .Setup(db => db.StringGetAsync(KEY, It.IsAny<CommandFlags>()))
            .ReturnsAsync(StoredValue);

        var table = CreateTable();

        var route = await table.GetRouteAsync(CLIENT_ID);

        Assert.NotNull(route);
        Assert.Equal(QUEUE, route!.Queue);
        Assert.Equal(Conn, route.ConnectionId);
    }

    [Fact]
    public async Task ReturnNullForAnUnknownClient()
    {
        var table = CreateTable();

        Assert.Null(await table.GetRouteAsync("NOBODY"));
    }

    // An expired key is indistinguishable from an absent one at this layer: Redis
    // drops it and StringGetAsync comes back null.
    [Fact]
    public async Task ReturnNullOnceTheEntryHasExpired()
    {
        var expired = false;
        _dbMock
            .Setup(db => db.StringGetAsync(KEY, It.IsAny<CommandFlags>()))
            .ReturnsAsync(() => expired ? RedisValue.Null : StoredValue);

        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);

        var route = await table.GetRouteAsync(CLIENT_ID);
        Assert.NotNull(route);
        Assert.Equal(QUEUE, route!.Queue);
        Assert.Equal(Conn, route.ConnectionId);

        expired = true;
        Assert.Null(await table.GetRouteAsync(CLIENT_ID));

        await table.UnregisterAsync(CLIENT_ID, Conn);
    }

    // Re-registering the same charger (reconnect) must not leave two refresh loops behind.
    [Fact]
    public async Task ReplaceTheEntryWhenTheSameClientRegistersTwice()
    {
        const string newQueue = "medinilla.ws.cafebabe.response";

        var newConn = Guid.NewGuid();

        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);
        await table.RegisterAsync(CLIENT_ID, newConn, newQueue);

        await table.RefreshEntryAsync(CLIENT_ID);

        _dbMock.Verify(db => db.StringSetAsync(
            KEY, $"{newQueue}|{newConn}", ExpectedTtl,
            It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Exactly(2));

        await table.UnregisterAsync(CLIENT_ID, newConn);
    }

    // Reconnect race: the old socket's teardown runs after the new socket registered.
    // It must leave the new entry, its refresh, and the key untouched.
    [Fact]
    public async Task IgnoreUnregisterFromASupersededConnection()
    {
        var newConn = Guid.NewGuid();

        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);
        await table.RegisterAsync(CLIENT_ID, newConn, QUEUE);

        await table.UnregisterAsync(CLIENT_ID, Conn);
        await table.RefreshEntryAsync(CLIENT_ID);

        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Never);
        _dbMock.Verify(db => db.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()), Times.Never);
        _transactionMock.Verify(t => t.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()), Times.Never);
        // The successor's register and the refresh. The first register wrote the old
        // connection's value, and the stale unregister left it alone.
        _dbMock.Verify(db => db.StringSetAsync(
            KEY, $"{QUEUE}|{newConn}", ExpectedTtl,
            It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.Exactly(2));

        await table.UnregisterAsync(CLIENT_ID, newConn);
        _transactionMock.Verify(t => t.KeyDeleteAsync(KEY, It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task CompareTheKeyAgainstThisConnectionsValueOnUnregister()
    {
        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);

        _transactionMock.Invocations.Clear();

        await table.UnregisterAsync(CLIENT_ID, Conn);

        _transactionMock.Verify(t => t.AddCondition(
            It.Is<Condition>(c => c.ToString() == $"{KEY} == {StoredValue}")), Times.Once);
        _transactionMock.Verify(t => t.KeyDeleteAsync(KEY, It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task DoNotTouchRedisWhenAStaleConnectionUnregisters()
    {
        var newConn = Guid.NewGuid();

        var table = CreateTable();
        await table.RegisterAsync(CLIENT_ID, Conn, QUEUE);
        await table.RegisterAsync(CLIENT_ID, newConn, QUEUE);

        _dbMock.Invocations.Clear();
        _transactionMock.Invocations.Clear();

        await table.UnregisterAsync(CLIENT_ID, Conn);

        Assert.Empty(_dbMock.Invocations);
        Assert.Empty(_transactionMock.Invocations);

        await table.UnregisterAsync(CLIENT_ID, newConn);
    }
}
