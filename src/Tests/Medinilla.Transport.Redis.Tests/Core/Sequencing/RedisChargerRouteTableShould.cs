using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing;

public class RedisChargerRouteTableShould
{
    private static ConnectionMultiplexer? Connect()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        return string.IsNullOrWhiteSpace(redisUri) ? null : ConnectionMultiplexer.Connect(redisUri);
    }

    private static string NewChargerId() => $"route-{Guid.NewGuid():N}";

    private static void AssertRouteTtl(TimeSpan? ttl)
    {
        Assert.NotNull(ttl);
        Assert.InRange(
            ttl!.Value,
            OcppSequencing.RouteTtl - TimeSpan.FromSeconds(10),
            OcppSequencing.RouteTtl + TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task RegisterThenGetReturnsTheRouteAndSetsTheTtl()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var table = new RedisChargerRouteTable(mux);
        var charger = NewChargerId();
        var route = new ChargerRoute("reply", "conn-1");

        try
        {
            await table.RegisterAsync(charger, route);

            Assert.Equal(route, await table.GetAsync(charger));
            AssertRouteTtl(await db.KeyTimeToLiveAsync(RedisOcppKeys.Route(charger)));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Route(charger));
        }
    }

    [Fact]
    public async Task GetManyReturnsOnlyTheRegisteredRoutes()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var table = new RedisChargerRouteTable(mux);
        var first = NewChargerId();
        var second = NewChargerId();
        var missing = NewChargerId();
        var firstRoute = new ChargerRoute("reply", "conn-1");
        var secondRoute = new ChargerRoute("reply", "conn-2");

        try
        {
            await table.RegisterAsync(first, firstRoute);
            await table.RegisterAsync(second, secondRoute);

            var routes = await table.GetManyAsync([first, second, missing]);

            Assert.Equal(2, routes.Count);
            Assert.Equal(firstRoute, routes[first]);
            Assert.Equal(secondRoute, routes[second]);
        }
        finally
        {
            await db.KeyDeleteAsync(new RedisKey[]
            {
                RedisOcppKeys.Route(first),
                RedisOcppKeys.Route(second),
                RedisOcppKeys.Route(missing),
            });
        }
    }

    [Fact]
    public async Task UnregisterWithStaleRouteLeavesTheNewerRouteAndMatchingRouteDeletesIt()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var table = new RedisChargerRouteTable(mux);
        var charger = NewChargerId();
        var older = new ChargerRoute("reply", "old-conn");
        var newer = new ChargerRoute("reply", "new-conn");

        try
        {
            await table.RegisterAsync(charger, older);
            await table.RegisterAsync(charger, newer);

            await table.UnregisterAsync(charger, older);
            Assert.Equal(newer, await table.GetAsync(charger));

            await table.UnregisterAsync(charger, newer);
            Assert.Null(await table.GetAsync(charger));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Route(charger));
        }
    }

    [Fact]
    public async Task RefreshWithStaleRouteDoesNotOverwriteTheNewerRoute()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var table = new RedisChargerRouteTable(mux);
        var charger = NewChargerId();
        var older = new ChargerRoute("reply", "old-conn");
        var newer = new ChargerRoute("reply", "new-conn");

        try
        {
            await table.RegisterAsync(charger, newer);

            await table.RefreshAsync(charger, older);

            Assert.Equal(newer, await table.GetAsync(charger));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Route(charger));
        }
    }

    [Fact]
    public async Task RefreshWithMatchingRouteExtendsTheTtl()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var table = new RedisChargerRouteTable(mux);
        var charger = NewChargerId();
        var route = new ChargerRoute("reply", "conn-1");

        try
        {
            await table.RegisterAsync(charger, route);
            await db.KeyExpireAsync(RedisOcppKeys.Route(charger), TimeSpan.FromSeconds(5));

            await table.RefreshAsync(charger, route);

            Assert.Equal(route, await table.GetAsync(charger));
            AssertRouteTtl(await db.KeyTimeToLiveAsync(RedisOcppKeys.Route(charger)));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Route(charger));
        }
    }

    [Fact]
    public async Task RefreshWhenKeyIsMissingRecreatesTheRoute()
    {
        using var mux = Connect();
        if (mux is null) return;

        var db = mux.GetDatabase();
        var table = new RedisChargerRouteTable(mux);
        var charger = NewChargerId();
        var route = new ChargerRoute("reply", "conn-1");

        try
        {
            await table.RefreshAsync(charger, route);

            Assert.Equal(route, await table.GetAsync(charger));
            AssertRouteTtl(await db.KeyTimeToLiveAsync(RedisOcppKeys.Route(charger)));
        }
        finally
        {
            await db.KeyDeleteAsync(RedisOcppKeys.Route(charger));
        }
    }
}
