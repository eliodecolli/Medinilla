using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

public abstract class OutboundCallQueueContract : IAsyncLifetime
{
    private readonly List<string> _chargers = [];

    protected abstract Task<IOutboundCallQueue?> CreateQueueAsync();

    // Returns only signals for chargerIds; other chargers' signals must be left in place.
    protected abstract Task<IReadOnlyList<string>> DrainReadySignalsAsync(
        IReadOnlyCollection<string> chargerIds);

    protected abstract Task CleanupAsync(IReadOnlyCollection<string> chargerIds);

    protected string NewChargerId()
    {
        var chargerId = $"contract-{Guid.NewGuid():N}";
        _chargers.Add(chargerId);
        return chargerId;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public virtual Task DisposeAsync() => CleanupAsync(_chargers);

    private static OutboundCall Call(string messageId, byte value)
        => new(messageId, "Reset", [value]);

    private static async Task<List<string>> DequeuedIdsAsync(
        IOutboundCallQueue queue,
        string chargerId,
        int count)
    {
        var ids = new List<string>();
        for (var index = 0; index < count; index++)
        {
            var call = await queue.TryDequeueAsync(chargerId);
            Assert.NotNull(call);
            ids.Add(call!.MessageId);
        }

        return ids;
    }

    [Fact]
    public async Task DequeueReturnsCallsInFifoOrder()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var charger = NewChargerId();

        await queue.EnqueueAsync(charger, Call("m-1", 1));
        await queue.EnqueueAsync(charger, Call("m-2", 2));
        await queue.EnqueueAsync(charger, Call("m-3", 3));

        Assert.Equal(["m-1", "m-2", "m-3"], await DequeuedIdsAsync(queue, charger, 3));
    }

    [Fact]
    public async Task DequeueOnAnEmptyQueueReturnsNull()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        Assert.Null(await queue.TryDequeueAsync(NewChargerId()));
    }

    [Fact]
    public async Task RequeueFrontPutsTheCallAheadOfOlderItems()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var charger = NewChargerId();

        await queue.EnqueueAsync(charger, Call("m-1", 1));
        await queue.EnqueueAsync(charger, Call("m-2", 2));
        await queue.RequeueFrontAsync(charger, Call("m-0", 0));

        Assert.Equal(["m-0", "m-1", "m-2"], await DequeuedIdsAsync(queue, charger, 3));
    }

    [Fact]
    public async Task HasPendingReflectsTheQueueContents()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var charger = NewChargerId();

        Assert.False(await queue.HasPendingAsync(charger));

        await queue.EnqueueAsync(charger, Call("m-1", 1));
        Assert.True(await queue.HasPendingAsync(charger));

        Assert.NotNull(await queue.TryDequeueAsync(charger));
        Assert.False(await queue.HasPendingAsync(charger));
    }

    [Fact]
    public async Task ListPendingChargersIncludesQueuedAndExcludesDrained()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var withItems = NewChargerId();
        var drained = NewChargerId();

        await queue.EnqueueAsync(withItems, Call("m-1", 1));
        await queue.EnqueueAsync(drained, Call("m-2", 2));
        Assert.NotNull(await queue.TryDequeueAsync(drained));

        var pending = new List<string>();
        await foreach (var charger in queue.ListPendingChargersAsync())
        {
            pending.Add(charger);
        }

        Assert.Contains(withItems, pending);
        Assert.DoesNotContain(drained, pending);
    }

    [Fact]
    public async Task PayloadBytesRoundTripUnchanged()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var charger = NewChargerId();
        var payload = new byte[] { 0, 1, 127, 128, 255 };

        await queue.EnqueueAsync(charger, new OutboundCall("m-1", "Reset", payload));

        var call = await queue.TryDequeueAsync(charger);

        Assert.NotNull(call);
        Assert.Equal("m-1", call!.MessageId);
        Assert.Equal("Reset", call.Action);
        Assert.Equal(payload, call.Payload);
    }

    [Fact]
    public async Task EnqueueProducesAReadySignalForTheCharger()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var charger = NewChargerId();

        await queue.EnqueueAsync(charger, Call("m-1", 1));

        var signals = await DrainReadySignalsAsync([charger]);

        Assert.Contains(charger, signals);
    }

    [Fact]
    public async Task SignalReadyProducesAReadySignalForTheCharger()
    {
        var queue = await CreateQueueAsync();
        if (queue is null) return;

        var charger = NewChargerId();

        await queue.SignalReadyAsync(charger);

        var signals = await DrainReadySignalsAsync([charger]);

        Assert.Contains(charger, signals);
    }
}
