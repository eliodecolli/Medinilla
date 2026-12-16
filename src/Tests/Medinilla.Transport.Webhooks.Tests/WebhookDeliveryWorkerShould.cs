using System.Net;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Webhooks.Configuration;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Transport.Webhooks.Tests;

public class WebhookDeliveryWorkerShould
{
    [Fact]
    public async Task ProcessEveryEntryInTheBatch()
    {
        var body = Event().ToByteArray();
        var feed = new FakeFeed(
            new Dictionary<int, IReadOnlyList<FeedEntry>>
            {
                [0] = [new FeedEntry("1-0", body), new FeedEntry("2-0", body)],
            });
        var worker = CreateWorker(feed);

        await worker.StartAsync(CancellationToken.None);

        await WaitUntilAsync(() => feed.ReadCalls >= 2);
        Assert.Equal(2, feed.Acknowledged.Count);
        Assert.Contains("1-0", feed.Acknowledged);
        Assert.Contains("2-0", feed.Acknowledged);

        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task KeepRunningAndReadAgainAfterTheFeedThrows()
    {
        var feed = new FakeFeed(new Dictionary<int, IReadOnlyList<FeedEntry>>(), throwOnReads: 2);
        var worker = CreateWorker(feed);

        await worker.StartAsync(CancellationToken.None);

        await WaitUntilAsync(() => feed.ReadCalls >= 4);

        await worker.StopAsync(CancellationToken.None);
    }

    private static WebhookOptions CreateOptions() => new()
    {
        IdleReadDelayMilliseconds = 1,
        ErrorBackoffSeconds = 0,
        ReadBatchSize = 10,
    };

    private static WebhookDeliveryWorker CreateWorker(FakeFeed feed)
    {
        var options = CreateOptions();
        var configuration = new ConfigurationBuilder().Build();
        var registry = new WebhookSubscriptionRegistry(
            options,
            new WebhookSecretResolver(configuration),
            NullLogger<WebhookSubscriptionRegistry>.Instance);
        var dispatcher = new WebhookDispatcher(
            new FakeHttpClientFactory(new HttpClient(new FixedStatusHandler())),
            registry,
            options,
            TimeProvider.System,
            NullLogger<WebhookDispatcher>.Instance);
        var processor = new WebhookDeliveryProcessor(
            feed,
            dispatcher,
            NullLogger<WebhookDeliveryProcessor>.Instance);

        return new WebhookDeliveryWorker(
            feed,
            options,
            processor,
            NullLogger<WebhookDeliveryWorker>.Instance);
    }

    private static MedinillaHttpEvent Event() => new()
    {
        EventId = Guid.NewGuid().ToString("D"),
        EventType = WebhookEventTypes.ChargerBootup,
        EventData = ByteString.CopyFromUtf8("payload"),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(10);
        }
    }

    private sealed class FakeFeed(
        Dictionary<int, IReadOnlyList<FeedEntry>> batches,
        int throwOnReads = 0) : IChargerEventFeed
    {
        private readonly Lock _lock = new();
        private int _readCalls;

        public List<string> Acknowledged { get; } = [];

        public int ReadCalls
        {
            get
            {
                lock (_lock)
                {
                    return _readCalls;
                }
            }
        }

        public Task<IReadOnlyList<FeedEntry>> ReadAsync(int max, CancellationToken ct = default)
        {
            int call;
            lock (_lock)
            {
                call = _readCalls++;
            }

            if (call < throwOnReads)
                throw new InvalidOperationException("Feed unavailable.");

            if (batches.TryGetValue(call, out var batch))
                return Task.FromResult(batch);

            return Task.FromResult<IReadOnlyList<FeedEntry>>([]);
        }

        public Task AcknowledgeAsync(string id, CancellationToken ct = default)
        {
            lock (_lock)
            {
                Acknowledged.Add(id);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FixedStatusHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private sealed class FakeHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
