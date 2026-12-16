using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using Moq;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing;

public class RedisChargerLocationStoreShould
{
    private const string CHARGER = "CHARGER-A";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const string CONNECTION = "conn-1";
    private const string OTHER_CONNECTION = "conn-2";
    private const long CONNECTED_AT = 1_730_000_000_000L;

    private static readonly string LocationKey = RedisOcppKeys.Location(CHARGER);
    private static readonly ChargerConnection Seen = new(ROUTING_KEY, CONNECTION, CONNECTED_AT);

    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<ITransaction> _transactionMock = new();
    private readonly FakeTimeProvider _timeProvider = new(CONNECTED_AT);

    public RedisChargerLocationStoreShould()
    {
        _dbMock
            .Setup(db => db.CreateTransaction(It.IsAny<object>()))
            .Returns(_transactionMock.Object);

        _transactionMock
            .Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);

        _transactionMock
            .Setup(t => t.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(true);
    }

    private RedisChargerLocationStore CreateStore() => new(_dbMock.Object, _timeProvider);

    private void GivenStored(string value)
        => _dbMock
            .Setup(db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()))
            .ReturnsAsync(value);

    private void GivenEmpty()
        => _dbMock
            .Setup(db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null);

    [Fact]
    public async Task ObserveMissingLocation_WritesItWithTtlAndReturnsCreated()
    {
        GivenEmpty();
        var store = CreateStore();

        var update = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Created, update);
        _transactionMock.Verify(t => t.AddCondition(
            It.Is<Condition>(c => c.ToString() == Condition.KeyNotExists(LocationKey).ToString())), Times.Once);
        _transactionMock.Verify(t => t.StringSetAsync(
            LocationKey,
            $"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}",
            OcppSequencing.LocationTtl), Times.Once);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ObserveSameConnection_ResetsTtlAndReturnsRefreshed()
    {
        GivenStored($"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT - 1000}");
        var store = CreateStore();

        var update = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Refreshed, update);
        _transactionMock.Verify(t => t.AddCondition(
            It.Is<Condition>(c => c.ToString() == Condition.StringEqual(
                LocationKey,
                $"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT - 1000}").ToString())), Times.Once);
        _transactionMock.Verify(t => t.StringSetAsync(
            LocationKey,
            $"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}",
            OcppSequencing.LocationTtl), Times.Once);
    }

    [Fact]
    public async Task ObserveNewerConnection_OverwritesAndReturnsReplaced()
    {
        var replacement = new ChargerConnection("new-routing", OTHER_CONNECTION, CONNECTED_AT + 1000);
        var oldValue = $"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}";
        GivenStored(oldValue);
        var store = CreateStore();

        var update = await store.ObserveAsync(CHARGER, replacement);

        Assert.Equal(LocationUpdate.Replaced, update);
        _transactionMock.Verify(t => t.AddCondition(
            It.Is<Condition>(c => c.ToString() == Condition.StringEqual(LocationKey, oldValue).ToString())), Times.Once);
        _transactionMock.Verify(t => t.StringSetAsync(
            LocationKey,
            $"new-routing|{OTHER_CONNECTION}|{CONNECTED_AT + 1000}",
            OcppSequencing.LocationTtl), Times.Once);
    }

    [Fact]
    public async Task ObserveOlderOrSameTimestampConnection_LeavesStoreAloneAndReturnsStale()
    {
        var stored = new ChargerConnection(ROUTING_KEY, OTHER_CONNECTION, CONNECTED_AT);
        GivenStored($"{stored.RoutingKey}|{stored.ConnectionId}|{stored.ConnectedAtUnixMs}");
        var store = CreateStore();

        var older = await store.ObserveAsync(CHARGER, Seen);
        var sameTimestamp = await store.ObserveAsync(
            CHARGER, new ChargerConnection(ROUTING_KEY, "conn-3", CONNECTED_AT));

        Assert.Equal(LocationUpdate.Stale, older);
        Assert.Equal(LocationUpdate.Stale, sameTimestamp);
        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Never);
        _transactionMock.Verify(t => t.StringSetAsync(
            It.IsAny<RedisKey>(),
            It.IsAny<RedisValue>(),
            It.IsAny<TimeSpan?>(),
            It.IsAny<bool>(),
            It.IsAny<When>(),
            It.IsAny<CommandFlags>()), Times.Never);
    }

    [Fact]
    public async Task ObserveRefreshedWithinRefreshInterval_MakesNoRedisCalls()
    {
        GivenStored($"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}");
        var store = CreateStore();

        var first = await store.ObserveAsync(CHARGER, Seen);
        var second = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Refreshed, first);
        Assert.Equal(LocationUpdate.Refreshed, second);
        _dbMock.Verify(
            db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()), Times.Once);
        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Once);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task ObserveRefreshedAfterRefreshInterval_WritesAgain()
    {
        GivenStored($"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}");
        var store = CreateStore();

        await store.ObserveAsync(CHARGER, Seen);
        _timeProvider.Advance(OcppSequencing.LocationRefreshInterval + TimeSpan.FromSeconds(1));
        var refreshed = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Refreshed, refreshed);
        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Exactly(2));
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ObserveWithBypassThrottle_StillReachesRedisWhenRecentlyRefreshed()
    {
        GivenStored($"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}");
        var store = CreateStore();

        await store.ObserveAsync(CHARGER, Seen);
        var update = await store.ObserveAsync(CHARGER, Seen, bypassRefreshThrottle: true);

        Assert.Equal(LocationUpdate.Refreshed, update);
        _dbMock.Verify(
            db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()), Times.Exactly(2));
        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Exactly(2));
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ObserveDifferentConnectionWithinRefreshInterval_IsNotThrottled()
    {
        var replacement = new ChargerConnection("new-routing", OTHER_CONNECTION, CONNECTED_AT + 1000);
        var oldValue = $"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}";
        GivenStored(oldValue);
        var store = CreateStore();

        await store.ObserveAsync(CHARGER, Seen);
        GivenStored($"{replacement.RoutingKey}|{replacement.ConnectionId}|{replacement.ConnectedAtUnixMs}");
        var update = await store.ObserveAsync(CHARGER, replacement);

        Assert.Equal(LocationUpdate.Refreshed, update);
        _dbMock.Verify(
            db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()), Times.Exactly(2));
        _dbMock.Verify(db => db.CreateTransaction(It.IsAny<object>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ObserveWhenConditionFails_RetriesWithFreshRead()
    {
        var newer = new ChargerConnection(ROUTING_KEY, OTHER_CONNECTION, CONNECTED_AT + 1000);
        _dbMock
            .SetupSequence(db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisValue.Null)
            .ReturnsAsync($"{newer.RoutingKey}|{newer.ConnectionId}|{newer.ConnectedAtUnixMs}");
        _transactionMock
            .SetupSequence(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
            .ReturnsAsync(false)
            .ReturnsAsync(true);
        var store = CreateStore();

        var update = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Stale, update);
        _dbMock.Verify(db => db.StringGetAsync(LocationKey, It.IsAny<CommandFlags>()), Times.Exactly(2));
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    [Fact]
    public async Task GetParsesRoutingKeyThatContainsPipes()
    {
        const string routingKey = "routing|with|pipes";
        GivenStored($"{routingKey}|{CONNECTION}|{CONNECTED_AT}");
        var store = CreateStore();

        var connection = await store.GetAsync(CHARGER);

        Assert.Equal(new ChargerConnection(routingKey, CONNECTION, CONNECTED_AT), connection);
    }

    [Fact]
    public async Task TryRemoveDeletesOnlyMatchingOwner()
    {
        GivenStored($"{ROUTING_KEY}|{CONNECTION}|{CONNECTED_AT}");
        var store = CreateStore();

        Assert.False(await store.TryRemoveAsync(CHARGER, OTHER_CONNECTION));
        Assert.True(await store.TryRemoveAsync(CHARGER, CONNECTION));

        _transactionMock.Verify(t => t.KeyDeleteAsync(LocationKey, It.IsAny<CommandFlags>()), Times.Once);
        _transactionMock.Verify(t => t.ExecuteAsync(It.IsAny<CommandFlags>()), Times.Once);
    }

    private sealed class FakeTimeProvider(long startUnixMs) : TimeProvider
    {
        private long _nowUnixMs = startUnixMs;

        public override DateTimeOffset GetUtcNow()
            => DateTimeOffset.FromUnixTimeMilliseconds(_nowUnixMs);

        public void Advance(TimeSpan by) => _nowUnixMs += (long)by.TotalMilliseconds;
    }
}
