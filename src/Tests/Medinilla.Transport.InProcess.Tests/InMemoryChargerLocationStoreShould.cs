using Medinilla.Core.Abstractions.Sequencing;
using Microsoft.Extensions.Time.Testing;

namespace Medinilla.Transport.InProcess.Tests;

public class InMemoryChargerLocationStoreShould
{
    private const string CHARGER = "CHARGER-A";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const string CONNECTION = "conn-1";
    private const string OTHER_CONNECTION = "conn-2";
    private const long CONNECTED_AT = 1_730_000_000_000L;

    private static readonly ChargerConnection Seen = new(ROUTING_KEY, CONNECTION, CONNECTED_AT);

    private readonly FakeTimeProvider _timeProvider = new(DateTimeOffset.FromUnixTimeMilliseconds(CONNECTED_AT));

    private InMemoryChargerLocationStore CreateStore() => new(_timeProvider);

    [Fact]
    public async Task ObserveMissingLocation_WritesItWithTtlAndReturnsCreated()
    {
        var store = CreateStore();

        var update = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Created, update);
        Assert.Equal(Seen, await store.GetAsync(CHARGER));

        _timeProvider.Advance(OcppSequencing.LocationTtl - TimeSpan.FromSeconds(1));
        Assert.Equal(Seen, await store.GetAsync(CHARGER));

        _timeProvider.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveSameConnection_ResetsTtlAndReturnsRefreshed()
    {
        var store = CreateStore();
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        _timeProvider.Advance(OcppSequencing.LocationRefreshInterval + TimeSpan.FromSeconds(1));
        var update = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Refreshed, update);

        _timeProvider.Advance(OcppSequencing.LocationTtl - TimeSpan.FromSeconds(1));
        Assert.Equal(Seen, await store.GetAsync(CHARGER));

        _timeProvider.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveNewerConnection_OverwritesAndReturnsReplaced()
    {
        var store = CreateStore();
        var replacement = new ChargerConnection("new-routing", OTHER_CONNECTION, CONNECTED_AT + 1000);
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        var update = await store.ObserveAsync(CHARGER, replacement);

        Assert.Equal(LocationUpdate.Replaced, update);
        Assert.Equal(replacement, await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveOlderOrSameTimestampConnection_LeavesStoreAloneAndReturnsStale()
    {
        var store = CreateStore();
        var stored = new ChargerConnection(ROUTING_KEY, OTHER_CONNECTION, CONNECTED_AT + 1000);
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, stored));

        var older = await store.ObserveAsync(CHARGER, Seen);
        var sameTimestamp = await store.ObserveAsync(
            CHARGER, new ChargerConnection(ROUTING_KEY, "conn-3", CONNECTED_AT + 1000));

        Assert.Equal(LocationUpdate.Stale, older);
        Assert.Equal(LocationUpdate.Stale, sameTimestamp);
        Assert.Equal(stored, await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveRefreshedWithinRefreshInterval_DoesNotResetTtl()
    {
        var store = CreateStore();
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        _timeProvider.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(LocationUpdate.Refreshed, await store.ObserveAsync(CHARGER, Seen));

        _timeProvider.Advance(OcppSequencing.LocationTtl - TimeSpan.FromSeconds(31));
        Assert.Equal(Seen, await store.GetAsync(CHARGER));

        _timeProvider.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveRefreshedAfterRefreshInterval_WritesAgain()
    {
        var store = CreateStore();
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        _timeProvider.Advance(OcppSequencing.LocationRefreshInterval + TimeSpan.FromSeconds(1));
        var refreshed = await store.ObserveAsync(CHARGER, Seen);

        Assert.Equal(LocationUpdate.Refreshed, refreshed);
        Assert.Equal(Seen, await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveWithBypassThrottle_RefreshesWhenRecentlyRefreshed()
    {
        var store = CreateStore();
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        _timeProvider.Advance(TimeSpan.FromSeconds(30));
        var update = await store.ObserveAsync(CHARGER, Seen, bypassRefreshThrottle: true);

        Assert.Equal(LocationUpdate.Refreshed, update);

        _timeProvider.Advance(OcppSequencing.LocationTtl - TimeSpan.FromSeconds(30) + TimeSpan.FromSeconds(1));
        Assert.Equal(Seen, await store.GetAsync(CHARGER));

        _timeProvider.Advance(OcppSequencing.LocationRefreshInterval);
        Assert.Null(await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ObserveDifferentConnectionWithinRefreshInterval_IsNotThrottled()
    {
        var store = CreateStore();
        var replacement = new ChargerConnection("new-routing", OTHER_CONNECTION, CONNECTED_AT + 1000);
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        var update = await store.ObserveAsync(CHARGER, replacement);

        Assert.Equal(LocationUpdate.Replaced, update);
        Assert.Equal(replacement, await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task ConcurrentObservesOfTwoConnectionsKeepTheNewerOne()
    {
        var store = new InMemoryChargerLocationStore();

        for (var i = 0; i < 10; i++)
        {
            var charger = $"loc-{Guid.NewGuid():N}";
            var older = new ChargerConnection("reply", $"old-{i}", 1_000_000 + i);
            var newer = new ChargerConnection("reply", $"new-{i}", 2_000_000 + i);

            await Task.WhenAll(
                Task.Run(() => store.ObserveAsync(charger, older)),
                Task.Run(() => store.ObserveAsync(charger, newer)));

            Assert.Equal(newer, await store.GetAsync(charger));
        }
    }

    [Fact]
    public async Task StaleObserveAfterNewerIsRejected()
    {
        var store = CreateStore();
        var newer = new ChargerConnection("reply", "new-conn", 2_000_000);
        var older = new ChargerConnection("reply", "old-conn", 1_000_000);

        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, newer));
        Assert.Equal(LocationUpdate.Stale, await store.ObserveAsync(CHARGER, older));
        Assert.Equal(newer, await store.GetAsync(CHARGER));
    }

    [Fact]
    public async Task TryRemoveDeletesOnlyMatchingOwner()
    {
        var store = CreateStore();
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));

        Assert.False(await store.TryRemoveAsync(CHARGER, OTHER_CONNECTION));
        Assert.Equal(Seen, await store.GetAsync(CHARGER));

        Assert.True(await store.TryRemoveAsync(CHARGER, CONNECTION));
        Assert.Null(await store.GetAsync(CHARGER));
        Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(CHARGER, Seen));
    }
}
