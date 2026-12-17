using Medinilla.RealTime;
using Medinilla.Transport.Redis.Core;
using System.Diagnostics;

namespace Medinilla.Transport.Redis.Tests.Core.Sequencing.Contracts;

public abstract class CoreMessageSourceContract : IAsyncLifetime
{
    private readonly List<string> _workQueues = [];

    protected abstract Task<IMessagePublisher?> CreatePublisherAsync();

    internal abstract Task<ICoreMessageSource?> CreateSourceAsync(string workQueue);

    protected abstract Task CleanupAsync(IReadOnlyCollection<string> workQueues);

    protected string NewWorkQueue()
    {
        var queue = $"contract-work-{Guid.NewGuid():N}";
        _workQueues.Add(queue);
        return queue;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public virtual Task DisposeAsync() => CleanupAsync(_workQueues);

    private static readonly byte[] Envelope = [0, 1, 2, 127, 128, 254, 255];

    [Fact]
    public async Task PublishedEnvelopeComesOutAsAWorkQueueMessageWithTheSameBytes()
    {
        var queue = NewWorkQueue();
        var publisher = await CreatePublisherAsync();
        var source = await CreateSourceAsync(queue);
        if (publisher is null || source is null) return;

        using var _ = publisher;

        await publisher.PublishAsync(queue, Envelope);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!cts.IsCancellationRequested)
        {
            var message = await source.ReceiveAsync(cts.Token);
            if (message is WorkQueueMessage work)
            {
                Assert.Equal(Envelope, work.Envelope);
                return;
            }
        }

        Assert.Fail("No work queue message arrived within the timeout.");
    }

    [Fact]
    public async Task ReturnsNullOnIdleWithinBackendWaitTime()
    {
        var source = await CreateSourceAsync(NewWorkQueue());
        if (source is null) return;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stopwatch = Stopwatch.StartNew();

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

            Assert.Fail($"Expected no work queue messages, got {message.GetType().Name}.");
        }

        Assert.Fail("No idle null was returned within the timeout.");
    }
}
