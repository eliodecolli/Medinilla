using System.Net;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Webhooks.Configuration;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Transport.Webhooks.Tests;

public class WebhookDeliveryProcessorShould
{
    [Fact]
    public async Task AcknowledgeOnSuccess()
    {
        var feed = new FakeFeed();
        var processor = CreateProcessor(feed, HttpStatusCode.OK, WebhookEventTypes.ChargerBootup);
        var body = Event(WebhookEventTypes.ChargerBootup).ToByteArray();

        await processor.ProcessAsync(new FeedEntry("1-0", body), CancellationToken.None);

        Assert.Equal(["1-0"], feed.Acknowledged);
    }

    [Fact]
    public async Task NotAcknowledgeWhenADeliveryFails()
    {
        var feed = new FakeFeed();
        var processor = CreateProcessor(feed, HttpStatusCode.InternalServerError, WebhookEventTypes.ChargerBootup);
        var body = Event(WebhookEventTypes.ChargerBootup).ToByteArray();

        await processor.ProcessAsync(new FeedEntry("1-0", body), CancellationToken.None);

        Assert.Empty(feed.Acknowledged);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("invalid-protobuf")]
    [InlineData("missing-event-id")]
    [InlineData("missing-event-type")]
    public async Task NotAcknowledgeInvalidEntries(string kind)
    {
        var payload = kind switch
        {
            "empty" => [],
            "invalid-protobuf" => new byte[] { 0xff, 0xff, 0xff, 0xff },
            "missing-event-id" => new MedinillaHttpEvent
            {
                EventType = WebhookEventTypes.ChargerBootup,
            }.ToByteArray(),
            "missing-event-type" => new MedinillaHttpEvent
            {
                EventId = Guid.NewGuid().ToString("D"),
            }.ToByteArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var feed = new FakeFeed();
        var processor = CreateProcessor(feed, HttpStatusCode.OK, WebhookEventTypes.ChargerBootup);

        await processor.ProcessAsync(new FeedEntry("1-0", payload), CancellationToken.None);

        Assert.Empty(feed.Acknowledged);
    }

    private static MedinillaHttpEvent Event(string eventType) => new()
    {
        EventId = Guid.NewGuid().ToString("D"),
        EventType = eventType,
        EventTimestamp = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(DateTime.UtcNow),
        EventData = ByteString.CopyFromUtf8("payload"),
    };

    private static WebhookDeliveryProcessor CreateProcessor(
        IChargerEventFeed feed,
        HttpStatusCode status,
        string? eventType)
    {
        var options = new WebhookOptions
        {
            MaxConcurrency = 2,
            Subscriptions =
            [
                new WebhookSubscriptionOptions
                {
                    Id = "target",
                    Url = "http://localhost/hook",
                    SigningSecretRef = "ok",
                    EventTypes = eventType is null ? null : [eventType],
                }
            ]
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Webhooks:Secrets:ok"] = "ok-secret",
            })
            .Build();

        var registry = new WebhookSubscriptionRegistry(
            options,
            new WebhookSecretResolver(configuration),
            NullLogger<WebhookSubscriptionRegistry>.Instance);

        var dispatcher = new WebhookDispatcher(
            new FakeHttpClientFactory(new HttpClient(new FixedStatusHandler(status))),
            registry,
            options,
            TimeProvider.System,
            NullLogger<WebhookDispatcher>.Instance);

        return new WebhookDeliveryProcessor(feed, dispatcher, NullLogger<WebhookDeliveryProcessor>.Instance);
    }

    private sealed class FakeFeed : IChargerEventFeed
    {
        public List<string> Acknowledged { get; } = [];

        public Task<IReadOnlyList<FeedEntry>> ReadAsync(int max, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FeedEntry>>([]);

        public Task AcknowledgeAsync(string id, CancellationToken ct = default)
        {
            Acknowledged.Add(id);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedStatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class FakeHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
