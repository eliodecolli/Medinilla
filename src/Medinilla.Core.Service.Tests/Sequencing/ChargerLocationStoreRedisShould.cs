using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Sequencing;
using StackExchange.Redis;

namespace Medinilla.Core.Service.Tests.Sequencing;

// Real Redis only. Every test returns early when MEDINILLA_REDIS_TEST_URI is unset.
public class ChargerLocationStoreRedisShould
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    private static ConnectionMultiplexer? Connect()
        => string.IsNullOrWhiteSpace(RedisUri) ? null : ConnectionMultiplexer.Connect(RedisUri!);

    private static string NewChargerId() => $"loc-{Guid.NewGuid():N}";

    [Fact]
    public async Task ConcurrentObservesOfTwoConnectionsKeepTheNewerOne()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var store = new RedisChargerLocationStore(mux);
        var chargers = new List<string>();

        try
        {
            for (var i = 0; i < 10; i++)
            {
                var charger = NewChargerId();
                chargers.Add(charger);
                var older = new ChargerConnection("reply", $"old-{i}", 1_000_000 + i);
                var newer = new ChargerConnection("reply", $"new-{i}", 2_000_000 + i);

                await Task.WhenAll(
                    Task.Run(() => store.ObserveAsync(charger, older)),
                    Task.Run(() => store.ObserveAsync(charger, newer)));

                Assert.Equal(newer, await store.GetAsync(charger));
            }
        }
        finally
        {
            foreach (var charger in chargers)
            {
                await db.KeyDeleteAsync(RedisOcppKeys.Location(charger));
            }
        }
    }

    [Fact]
    public async Task StaleObserveAfterNewerIsRejected()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();
        var store = new RedisChargerLocationStore(mux);
        var newer = new ChargerConnection("reply", "new-conn", 2_000_000);
        var older = new ChargerConnection("reply", "old-conn", 1_000_000);

        try
        {
            Assert.Equal(LocationUpdate.Created, await store.ObserveAsync(charger, newer));
            Assert.Equal(LocationUpdate.Stale, await store.ObserveAsync(charger, older));
            Assert.Equal(newer, await store.GetAsync(charger));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Location(charger));
        }
    }

    [Fact]
    public async Task ObserveSetsTheLocationTtl()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();
        var store = new RedisChargerLocationStore(mux);

        try
        {
            await store.ObserveAsync(charger, new ChargerConnection("reply", "conn-1", 1_000_000));

            var ttl = await db.KeyTimeToLiveAsync(RedisOcppKeys.Location(charger));
            Assert.NotNull(ttl);
            Assert.InRange(ttl!.Value, OcppSequencing.LocationTtl - TimeSpan.FromSeconds(10), OcppSequencing.LocationTtl);
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Location(charger));
        }
    }

    [Fact]
    public async Task RemoveOnlyByTheOwner()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = NewChargerId();
        var db = mux.GetDatabase();
        var store = new RedisChargerLocationStore(mux);
        var owner = new ChargerConnection("reply", "owner-conn", 1_000_000);

        try
        {
            await store.ObserveAsync(charger, owner);

            Assert.False(await store.TryRemoveAsync(charger, "other-conn"));
            Assert.Equal(owner, await store.GetAsync(charger));

            Assert.True(await store.TryRemoveAsync(charger, owner.ConnectionId));
            Assert.Null(await store.GetAsync(charger));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Location(charger));
        }
    }
}
