using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.v1;
using Moq;
using System.Runtime.CompilerServices;

namespace Medinilla.Core.Ocpp201.Tests;

public class OcppCallSequencerShould
{
    private const string CHARGER = "CHARGER-A";
    private const string CONN = "conn-1";
    private const string MESSAGE = "m-1";

    private readonly Mock<ICallStateStore> _stateStore = new();
    private readonly Mock<IOutboundCallQueue> _outboundQueue = new();

    private OcppCallSequencer CreateSequencer() => new(_stateStore.Object, _outboundQueue.Object);

    private static OutboundCall Call(string messageId = MESSAGE)
        => new(messageId, "Reset", [1, 2, 3]);

    [Fact]
    public async Task TryActivateInboundUsesTheStateStore()
    {
        _stateStore
            .Setup(s => s.TryAcquireAsync(CallDirection.Inbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var call = new ActiveCall(MESSAGE, CONN);
        Assert.True(await CreateSequencer().TryActivateInboundAsync(CHARGER, call));

        _stateStore.Verify(
            s => s.TryAcquireAsync(CallDirection.Inbound, CHARGER, call, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EnqueueOutboundUsesTheQueue()
    {
        var call = Call();

        await CreateSequencer().EnqueueOutboundAsync(CHARGER, call);

        _outboundQueue.Verify(
            q => q.EnqueueAsync(CHARGER, call, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ReturnNullWhenThePlaceholderCannotBeAcquired()
    {
        _stateStore
            .Setup(s => s.TryAcquireAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        _outboundQueue.Verify(
            q => q.TryDequeueAsync(CHARGER, It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ReleaseThePlaceholderWhenTheDequeueReturnsNoCall()
    {
        ActiveCall? released = null;

        _stateStore
            .Setup(s => s.TryAcquireAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _outboundQueue
            .Setup(q => q.TryDequeueAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OutboundCall?)null);
        _stateStore
            .Setup(s => s.TryReleaseAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .Callback<CallDirection, string, ActiveCall, CancellationToken>((_, _, call, _) => released = call)
            .ReturnsAsync(true);
        _outboundQueue
            .Setup(q => q.HasPendingAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        Assert.NotNull(released);
        Assert.StartsWith("claim:", released.Value.MessageId);
        Assert.Equal(CONN, released.Value.ConnectionId);
        _outboundQueue.Verify(
            q => q.SignalReadyAsync(CHARGER, It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ReleaseThePlaceholderWhenTheDequeuedItemIsDropped()
    {
        _stateStore
            .Setup(s => s.TryAcquireAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _outboundQueue
            .Setup(q => q.TryDequeueAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OutboundCall?)null);
        _stateStore
            .Setup(s => s.TryReleaseAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _outboundQueue
            .Setup(q => q.HasPendingAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        _stateStore.Verify(
            s => s.TryReleaseAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _outboundQueue.Verify(
            q => q.SignalReadyAsync(CHARGER, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SwapThePlaceholderForTheMessageIdWhenTheClaimSucceeds()
    {
        var call = Call();
        ActiveCall? expected = null;
        ActiveCall? replacement = null;

        _stateStore
            .Setup(s => s.TryAcquireAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _outboundQueue
            .Setup(q => q.TryDequeueAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);
        _stateStore
            .Setup(s => s.TryReplaceAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .Callback<CallDirection, string, ActiveCall, ActiveCall, CancellationToken>(
                (_, _, current, next, _) =>
                {
                    expected = current;
                    replacement = next;
                })
            .ReturnsAsync(true);

        Assert.Same(call, await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        Assert.NotNull(expected);
        Assert.StartsWith("claim:", expected.Value.MessageId);
        Assert.Equal(new ActiveCall(MESSAGE, CONN), replacement);
        _outboundQueue.Verify(
            q => q.RequeueFrontAsync(CHARGER, It.IsAny<OutboundCall>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RequeueTheCallAtTheFrontWhenTheSwapLoses()
    {
        var call = Call();

        _stateStore
            .Setup(s => s.TryAcquireAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _outboundQueue
            .Setup(q => q.TryDequeueAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);
        _stateStore
            .Setup(s => s.TryReplaceAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        Assert.Null(await CreateSequencer().TryClaimNextOutboundAsync(CHARGER, CONN));

        _outboundQueue.Verify(
            q => q.RequeueFrontAsync(CHARGER, call, It.IsAny<CancellationToken>()),
            Times.Once);
        _stateStore.Verify(
            s => s.TryReleaseAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(true, true, true, 1)]
    [InlineData(true, false, true, 0)]
    [InlineData(false, true, false, 0)]
    [InlineData(false, false, false, 0)]
    public async Task ReleaseOutboundReSignalsOnlyWhenItClearedAndWorkIsPending(
        bool cleared,
        bool pending,
        bool expectedResult,
        int expectedSignals)
    {
        _stateStore
            .Setup(s => s.TryReleaseAsync(CallDirection.Outbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(cleared);
        _outboundQueue
            .Setup(q => q.HasPendingAsync(CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pending);

        var released = await CreateSequencer().ReleaseAsync(
            CallDirection.Outbound, CHARGER, new ActiveCall(MESSAGE, CONN));

        Assert.Equal(expectedResult, released);
        _outboundQueue.Verify(
            q => q.HasPendingAsync(CHARGER, It.IsAny<CancellationToken>()),
            cleared ? Times.Once() : Times.Never());
        _outboundQueue.Verify(
            q => q.SignalReadyAsync(CHARGER, It.IsAny<CancellationToken>()),
            Times.Exactly(expectedSignals));
    }

    [Fact]
    public async Task NeverSignalReadyWhenReleasingInbound()
    {
        _stateStore
            .Setup(s => s.TryReleaseAsync(CallDirection.Inbound, CHARGER, It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        Assert.True(await CreateSequencer().ReleaseAsync(
            CallDirection.Inbound, CHARGER, new ActiveCall(MESSAGE, CONN)));

        _outboundQueue.Verify(
            q => q.HasPendingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _outboundQueue.Verify(
            q => q.SignalReadyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task KeepOnlyChargersWithoutAnActiveOutboundCallWhenScanningStranded()
    {
        _outboundQueue
            .Setup(q => q.ListPendingChargersAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => ToAsync(["a", "b", "c"], ct));
        _stateStore
            .Setup(s => s.GetAsync(CallDirection.Outbound, "a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall(MESSAGE, CONN));
        _stateStore
            .Setup(s => s.GetAsync(CallDirection.Outbound, "b", It.IsAny<CancellationToken>()))
            .ReturnsAsync((ActiveCall?)null);
        _stateStore
            .Setup(s => s.GetAsync(CallDirection.Outbound, "c", It.IsAny<CancellationToken>()))
            .ReturnsAsync((ActiveCall?)null);

        var results = new List<string>();
        await foreach (var charger in CreateSequencer().ScanStrandedOutboundAsync())
        {
            results.Add(charger);
        }

        Assert.Equal(["b", "c"], results);
    }

    [Fact]
    public async Task GetActiveUsesTheStateStore()
    {
        var active = new ActiveCall(MESSAGE, CONN);
        _stateStore
            .Setup(s => s.GetAsync(CallDirection.Outbound, CHARGER, It.IsAny<CancellationToken>()))
            .ReturnsAsync(active);

        Assert.Equal(active, await CreateSequencer().GetActiveAsync(CallDirection.Outbound, CHARGER));
    }

    [Fact]
    public async Task SignalReadyUsesTheQueue()
    {
        await CreateSequencer().SignalReadyAsync(CHARGER);

        _outboundQueue.Verify(
            q => q.SignalReadyAsync(CHARGER, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ScanActiveUsesTheStateStore()
    {
        var expected = (ChargerId: CHARGER, Call: new ActiveCall(MESSAGE, CONN), Age: TimeSpan.FromSeconds(30));
        _stateStore
            .Setup(s => s.ListAsync(CallDirection.Inbound, It.IsAny<CancellationToken>()))
            .Returns((CallDirection _, CancellationToken ct) => ToAsync([expected], ct));

        var results = new List<(string ChargerId, ActiveCall Call, TimeSpan Age)>();
        await foreach (var result in CreateSequencer().ScanActiveAsync(CallDirection.Inbound))
        {
            results.Add(result);
        }

        Assert.Equal([expected], results);
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(
        IEnumerable<T> items,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            yield return item;
            await Task.Yield();
        }
    }
}
