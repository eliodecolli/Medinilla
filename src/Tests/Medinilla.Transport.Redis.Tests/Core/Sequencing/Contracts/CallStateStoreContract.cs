using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

public abstract class CallStateStoreContract : IAsyncLifetime
{
    private const string CONNECTION = "conn-a";

    private readonly List<string> _chargers = [];

    protected abstract Task<ICallStateStore?> CreateStoreAsync();

    protected abstract Task CleanupAsync(IReadOnlyCollection<string> chargerIds);

    protected string NewChargerId()
    {
        var chargerId = $"contract-{Guid.NewGuid():N}";
        _chargers.Add(chargerId);
        return chargerId;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public virtual Task DisposeAsync() => CleanupAsync(_chargers);

    private static ActiveCall Call(string messageId, string connectionId = CONNECTION)
        => new(messageId, connectionId);

    [Fact]
    public async Task AcquireWorksOnlyOnce()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, Call("m-1")));
        Assert.False(await store.TryAcquireAsync(CallDirection.Inbound, charger, Call("m-2")));
    }

    [Fact]
    public async Task AcquireIsIndependentPerDirectionAndPerCharger()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var otherCharger = NewChargerId();

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, Call("m-1")));
        Assert.True(await store.TryAcquireAsync(CallDirection.Outbound, charger, Call("m-2")));
        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, otherCharger, Call("m-3")));
    }

    [Fact]
    public async Task GetReturnsWhatWasAcquiredAndNullWhenEmpty()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var call = Call("m-1");

        Assert.Null(await store.GetAsync(CallDirection.Inbound, charger));

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, call));

        Assert.Equal(call, await store.GetAsync(CallDirection.Inbound, charger));
    }

    [Fact]
    public async Task ReplaceWithTheWrongExpectedValueFailsAndLeavesTheValueUnchanged()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var call = Call("m-1");

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, call));

        Assert.False(await store.TryReplaceAsync(
            CallDirection.Inbound, charger, Call("wrong-id"), Call("m-2")));
        Assert.False(await store.TryReplaceAsync(
            CallDirection.Inbound, charger, Call("m-1", "wrong-connection"), Call("m-2")));

        Assert.Equal(call, await store.GetAsync(CallDirection.Inbound, charger));
    }

    [Fact]
    public async Task ReplaceWithTheRightExpectedValueSucceeds()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var replacement = Call("m-2", "conn-b");

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, Call("m-1")));

        Assert.True(await store.TryReplaceAsync(
            CallDirection.Inbound, charger, Call("m-1"), replacement));

        Assert.Equal(replacement, await store.GetAsync(CallDirection.Inbound, charger));
    }

    [Fact]
    public async Task ReleaseWithAMismatchedMessageOrConnectionFailsAndKeepsTheValue()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var call = Call("m-1");

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, call));

        Assert.False(await store.TryReleaseAsync(
            CallDirection.Inbound, charger, Call("wrong-id")));
        Assert.False(await store.TryReleaseAsync(
            CallDirection.Inbound, charger, Call("m-1", "wrong-connection")));

        Assert.Equal(call, await store.GetAsync(CallDirection.Inbound, charger));
    }

    [Fact]
    public async Task ReleaseWithTheRightValueClearsTheCall()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var call = Call("m-1");

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, call));

        Assert.True(await store.TryReleaseAsync(CallDirection.Inbound, charger, call));

        Assert.Null(await store.GetAsync(CallDirection.Inbound, charger));
    }

    [Fact]
    public async Task ListIncludesAnAcquiredCallWithASmallNonNegativeAge()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var call = Call("m-1");

        Assert.True(await store.TryAcquireAsync(CallDirection.Inbound, charger, call));

        var listed = new List<(string ChargerId, ActiveCall Call, TimeSpan Age)>();
        await foreach (var entry in store.ListAsync(CallDirection.Inbound))
        {
            if (entry.ChargerId == charger)
            {
                listed.Add(entry);
            }
        }

        var found = Assert.Single(listed);
        Assert.Equal(call, found.Call);
        Assert.True(found.Age >= TimeSpan.Zero);
        Assert.True(found.Age < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ConcurrentAcquiresProduceExactlyOneWinner()
    {
        var store = await CreateStoreAsync();
        if (store is null) return;

        var charger = NewChargerId();
        var winners = 0;

        var attempts = Enumerable.Range(0, 20).Select(index => Task.Run(async () =>
        {
            if (await store.TryAcquireAsync(CallDirection.Inbound, charger, Call($"m-{index}")))
            {
                Interlocked.Increment(ref winners);
            }
        }));

        await Task.WhenAll(attempts);

        Assert.Equal(1, winners);
    }
}
