using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess.Tests;

public class InMemoryChargerRouteTableShould
{
    private const string CHARGER = "CHARGER-A";
    private static readonly ChargerRoute Route = new("reply", "conn-1", "ocpp2.0.1");
    private static readonly ChargerRoute OtherRoute = new("reply", "conn-2", "ocpp1.6");

    private InMemoryChargerRouteTable CreateTable() => new();

    [Fact]
    public async Task RegisterThenGetReturnsTheRoute()
    {
        var table = CreateTable();

        await table.RegisterAsync(CHARGER, Route);

        Assert.Equal(Route, await table.GetAsync(CHARGER));
    }

    [Fact]
    public async Task RegisterOverwritesThePreviousRoute()
    {
        var table = CreateTable();
        await table.RegisterAsync(CHARGER, Route);

        await table.RegisterAsync(CHARGER, OtherRoute);

        Assert.Equal(OtherRoute, await table.GetAsync(CHARGER));
    }

    [Fact]
    public async Task GetManyReturnsOnlyTheRegisteredRoutes()
    {
        var table = CreateTable();
        await table.RegisterAsync(CHARGER, Route);
        await table.RegisterAsync("CHARGER-B", OtherRoute);

        var routes = await table.GetManyAsync([CHARGER, "CHARGER-B", "missing"]);

        Assert.Equal(2, routes.Count);
        Assert.Equal(Route, routes[CHARGER]);
        Assert.Equal(OtherRoute, routes["CHARGER-B"]);
    }

    [Fact]
    public async Task UnregisterWithStaleRouteLeavesTheNewerRouteAndMatchingRouteDeletesIt()
    {
        var table = CreateTable();
        await table.RegisterAsync(CHARGER, OtherRoute);

        await table.UnregisterAsync(CHARGER, Route);
        Assert.Equal(OtherRoute, await table.GetAsync(CHARGER));

        await table.UnregisterAsync(CHARGER, OtherRoute);
        Assert.Null(await table.GetAsync(CHARGER));
    }

    [Fact]
    public async Task RefreshWithStaleRouteDoesNotOverwriteTheNewerRoute()
    {
        var table = CreateTable();
        await table.RegisterAsync(CHARGER, OtherRoute);

        await table.RefreshAsync(CHARGER, Route);

        Assert.Equal(OtherRoute, await table.GetAsync(CHARGER));
    }

    [Fact]
    public async Task RefreshWithMatchingRouteKeepsIt()
    {
        var table = CreateTable();
        await table.RegisterAsync(CHARGER, Route);

        await table.RefreshAsync(CHARGER, Route);

        Assert.Equal(Route, await table.GetAsync(CHARGER));
    }

    [Fact]
    public async Task RefreshWhenKeyIsMissingRecreatesTheRoute()
    {
        var table = CreateTable();

        await table.RefreshAsync(CHARGER, Route);

        Assert.Equal(Route, await table.GetAsync(CHARGER));
    }
}
