using Medinilla.Core.Abstractions.Sequencing;
using Microsoft.Extensions.Time.Testing;

namespace Medinilla.Transport.InProcess.Tests;

public class InMemoryRoutingTableShould
{
    private readonly FakeTimeProvider _timeProvider = new(DateTimeOffset.FromUnixTimeMilliseconds(1_730_000_000_000L));

    private InMemoryRoutingTable CreateTable() => new(new InMemoryRoutingTableStore(_timeProvider));

    [Fact]
    public async Task AddTryGetAndRemoveRoundTrip()
    {
        var table = CreateTable();

        await table.Add("m-1", "reply-1");

        Assert.Equal("reply-1", await table.TryGetValue("m-1"));

        await table.Remove("m-1");

        Assert.Null(await table.TryGetValue("m-1"));
    }

    [Fact]
    public async Task TryGetValueReturnsNullWhenMissing()
    {
        var table = CreateTable();

        Assert.Null(await table.TryGetValue("missing"));
    }

    [Fact]
    public async Task AddExpiresAfterRoutingEntryTtl()
    {
        var table = CreateTable();
        await table.Add("m-1", "reply-1");

        _timeProvider.Advance(OcppSequencing.RoutingEntryTtl - TimeSpan.FromSeconds(1));
        Assert.Equal("reply-1", await table.TryGetValue("m-1"));

        _timeProvider.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(await table.TryGetValue("m-1"));
    }

    [Fact]
    public async Task AddOverwritesValueAndResetsTtl()
    {
        var table = CreateTable();
        await table.Add("m-1", "old");

        _timeProvider.Advance(OcppSequencing.RoutingEntryTtl - TimeSpan.FromSeconds(10));
        await table.Add("m-1", "new");

        _timeProvider.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal("new", await table.TryGetValue("m-1"));

        _timeProvider.Advance(OcppSequencing.RoutingEntryTtl);
        Assert.Null(await table.TryGetValue("m-1"));
    }

    [Fact]
    public async Task BackingStoreIsSharedBetweenTables()
    {
        var store = new InMemoryRoutingTableStore(_timeProvider);
        var first = new InMemoryRoutingTable(store);
        var second = new InMemoryRoutingTable(store);

        await first.Add("m-1", "reply-1");
        Assert.Equal("reply-1", await second.TryGetValue("m-1"));

        await second.Remove("m-1");
        Assert.Null(await first.TryGetValue("m-1"));
    }
}
