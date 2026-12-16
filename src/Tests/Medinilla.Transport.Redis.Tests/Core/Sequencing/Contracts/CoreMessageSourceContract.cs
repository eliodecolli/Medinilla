using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Core;
using Medinilla.RealTime;
using System.Diagnostics;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

public abstract class CoreMessageSourceContract : IAsyncLifetime
{
    private readonly List<string> _ingressChannels = [];
    private readonly List<string> _chargers = [];

    protected abstract Task<IMessagePublisher?> CreatePublisherAsync();

    protected abstract Task<IOutboundCallQueue?> CreateQueueAsync();

    internal abstract Task<ICoreMessageSource?> CreateSourceAsync(string ingressChannel);

    // Returns only the ready signal for chargerId; other chargers' signals must be left in place.
    protected abstract Task PutBackForeignReadySignalAsync(string chargerId);

    protected abstract Task CleanupAsync(
        IReadOnlyCollection<string> ingressChannels,
        IReadOnlyCollection<string> chargerIds);

    protected string NewIngressChannel()
    {
        var channel = $"contract-ingress-{Guid.NewGuid():N}";
        _ingressChannels.Add(channel);
        return channel;
    }

    protected string NewChargerId()
    {
        var chargerId = $"contract-{Guid.NewGuid():N}";
        _chargers.Add(chargerId);
        return chargerId;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public virtual Task DisposeAsync() => CleanupAsync(_ingressChannels, _chargers);

    private static readonly byte[] Envelope = [0, 1, 2, 127, 128, 254, 255];

    [Fact]
    public async Task PublishedEnvelopeComesOutAsAnIngressMessageWithTheSameBytes()
    {
        var channel = NewIngressChannel();
        var publisher = await CreatePublisherAsync();
        var source = await CreateSourceAsync(channel);
        if (publisher is null || source is null) return;

        using var _ = publisher;

        await publisher.PublishAsync(channel, Envelope);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!cts.IsCancellationRequested)
        {
            var message = await source.ReceiveAsync(cts.Token);
            if (message is IngressMessage ingress)
            {
                Assert.Equal(Envelope, ingress.Envelope);
                return;
            }

            if (message is ChargerReadyMessage foreign)
            {
                await PutBackForeignReadySignalAsync(foreign.ChargerId);
            }
        }

        Assert.Fail("No ingress message arrived within the timeout.");
    }

    [Fact]
    public async Task SignalReadyComesOutAsAChargerReadyMessage()
    {
        var queue = await CreateQueueAsync();
        var source = await CreateSourceAsync(NewIngressChannel());
        if (queue is null || source is null) return;

        var charger = NewChargerId();
        await queue.SignalReadyAsync(charger);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!cts.IsCancellationRequested)
        {
            var message = await source.ReceiveAsync(cts.Token);
            if (message is ChargerReadyMessage ready)
            {
                if (ready.ChargerId == charger)
                {
                    Assert.Equal(charger, ready.ChargerId);
                    return;
                }

                await PutBackForeignReadySignalAsync(ready.ChargerId);
            }
        }

        Assert.Fail("No ready signal arrived within the timeout.");
    }

    [Fact]
    public async Task BackedUpIngressAndReadySignalsBothComeOutWithoutStarvingEachOther()
    {
        var channel = NewIngressChannel();
        var publisher = await CreatePublisherAsync();
        var queue = await CreateQueueAsync();
        var source = await CreateSourceAsync(channel);
        if (publisher is null || queue is null || source is null) return;

        using var _ = publisher;

        var charger = NewChargerId();
        const int backlog = 4;

        for (var index = 0; index < backlog; index++)
        {
            await publisher.PublishAsync(channel, Envelope);
            await queue.SignalReadyAsync(charger);
        }

        var sawIngress = false;
        var sawReady = false;
        var ownReceived = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        while ((!sawIngress || !sawReady) && !cts.IsCancellationRequested && ownReceived < backlog)
        {
            var message = await source.ReceiveAsync(cts.Token);
            if (message is IngressMessage)
            {
                sawIngress = true;
                ownReceived++;
            }
            else if (message is ChargerReadyMessage ready)
            {
                if (ready.ChargerId == charger)
                {
                    sawReady = true;
                    ownReceived++;
                }
                else
                {
                    await PutBackForeignReadySignalAsync(ready.ChargerId);
                }
            }
        }

        Assert.True(sawIngress, "Ingress messages were starved by ready signals.");
        Assert.True(sawReady, "Ready signals were starved by ingress messages.");
    }

    [Fact]
    public async Task ReturnsNullOnIdleWithinBackendWaitTime()
    {
        var source = await CreateSourceAsync(NewIngressChannel());
        if (source is null) return;

        var foreign = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stopwatch = Stopwatch.StartNew();

        try
        {
            while (!cts.IsCancellationRequested)
            {
                var message = await source.ReceiveAsync(cts.Token);
                if (message is null)
                {
                    stopwatch.Stop();
                    Assert.True(
                        stopwatch.Elapsed < TimeSpan.FromSeconds(12),
                        $"Idle receive took {stopwatch.Elapsed}.");
                    return;
                }

                if (message is ChargerReadyMessage ready)
                {
                    foreign.Add(ready.ChargerId);
                    continue;
                }

                Assert.Fail($"Expected no ingress messages, got {message.GetType().Name}.");
            }
        }
        finally
        {
            foreach (var chargerId in foreign)
            {
                await PutBackForeignReadySignalAsync(chargerId);
            }
        }

        Assert.Fail("No idle null was returned within the timeout.");
    }
}
