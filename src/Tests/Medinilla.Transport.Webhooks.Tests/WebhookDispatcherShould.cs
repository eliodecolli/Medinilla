using System.Net;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Webhooks.Configuration;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Transport.Webhooks.Tests;

public class WebhookDispatcherShould
{
    [Fact]
    public async Task DeliverMatchingSubscriptionsWithTheOriginalBodyAndReportMixedOutcomes()
    {
        var options = Options(
            Subscription("ok", "http://localhost/ok", "ok", WebhookEventTypes.ChargerBootup),
            Subscription("bad", "http://localhost/bad", "bad", WebhookEventTypes.ChargerBootup),
            Subscription("filtered-out", "http://localhost/other", "other", WebhookEventTypes.ConnectorStatus));
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath == "/ok" ? HttpStatusCode.OK : HttpStatusCode.InternalServerError);
        var dispatcher = CreateDispatcher(options, handler);

        var httpEvent = new MedinillaHttpEvent
        {
            EventId = Guid.NewGuid().ToString("D"),
            EventType = WebhookEventTypes.ChargerBootup,
            EventTimestamp = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(DateTime.UtcNow),
            EventData = ByteString.CopyFromUtf8("payload"),
        };
        var body = httpEvent.ToByteArray();

        var result = await dispatcher.DispatchAsync(httpEvent, body, CancellationToken.None);

        Assert.Equal(2, result.Matched);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.True(result.HasFailures);
        Assert.Equal(2, handler.Requests.Count);

        var ok = Assert.Single(handler.Requests, request => request.Url.AbsolutePath == "/ok");
        Assert.Equal("application/protobuf", ok.ContentType);
        Assert.Equal(httpEvent.EventId, ok.EventId);
        Assert.Equal(WebhookEventTypes.ChargerBootup, ok.EventType);
        Assert.Equal(body, ok.Body);

        // The signature covers the timestamp and the exact bytes on the wire.
        var expected = WebhookSigner.ComputeSignature("ok-secret", ok.Timestamp!, ok.Body);
        Assert.Equal(expected, ok.Signature);
    }

    [Fact]
    public async Task LogOneLineWithoutAStackTraceWhenTheEndpointIsUnreachable()
    {
        var logger = new RecordingLogger();
        var dispatcher = CreateDispatcher(
            Options(Subscription("ok", "http://localhost/ok", "ok", WebhookEventTypes.ChargerBootup)),
            new RecordingHandler(_ => throw new HttpRequestException("Connection refused (localhost:80)")),
            logger);
        var httpEvent = new MedinillaHttpEvent
        {
            EventId = Guid.NewGuid().ToString("D"),
            EventType = WebhookEventTypes.ChargerBootup,
        };

        var result = await dispatcher.DispatchAsync(httpEvent, httpEvent.ToByteArray(), CancellationToken.None);

        Assert.Equal(1, result.Failed);
        var (level, message, exception) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("Connection refused (localhost:80)", message);
        Assert.DoesNotContain('\n', message);
        Assert.Null(exception);
    }

    [Fact]
    public async Task AcknowledgeableWhenNoSubscriptionMatches()
    {
        var dispatcher = CreateDispatcher(
            Options(Subscription(
                "bootup-only",
                "http://localhost/ok",
                "ok",
                WebhookEventTypes.ChargerBootup)),
            new RecordingHandler(_ => HttpStatusCode.OK));

        var httpEvent = new MedinillaHttpEvent
        {
            EventId = Guid.NewGuid().ToString("D"),
            EventType = WebhookEventTypes.ConnectorStatus,
        };

        var result = await dispatcher.DispatchAsync(
            httpEvent,
            httpEvent.ToByteArray(),
            CancellationToken.None);

        Assert.Equal(0, result.Matched);
        Assert.False(result.HasFailures);
    }

    [Fact]
    public void SkipDisabledSubscriptionsWithoutResolvingTheirSecret()
    {
        var disabled = Subscription("disabled", "http://localhost/disabled", "missing", null);
        disabled.Enabled = false;

        var registry = CreateRegistry(Options(disabled));

        Assert.Empty(registry.Match(WebhookEventTypes.ChargerBootup));
    }

    [Fact]
    public void RejectAnInvalidSubscriptionUrl()
    {
        var invalid = Subscription("invalid", "not-a-url", "ok", null);

        Assert.Throws<InvalidOperationException>(() => CreateRegistry(Options(invalid)));
    }

    private static WebhookDispatcher CreateDispatcher(
        WebhookOptions options,
        RecordingHandler handler,
        ILogger<WebhookDispatcher>? logger = null)
    {
        var registry = CreateRegistry(options);
        return new WebhookDispatcher(
            new FakeHttpClientFactory(new HttpClient(handler)),
            registry,
            options,
            TimeProvider.System,
            logger ?? NullLogger<WebhookDispatcher>.Instance);
    }

    private sealed class RecordingLogger : ILogger<WebhookDispatcher>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }

    private static WebhookSubscriptionRegistry CreateRegistry(WebhookOptions options)
    {
        options.Secrets["ok"] = "ok-secret";
        options.Secrets["bad"] = "bad-secret";
        options.Secrets["other"] = "other-secret";

        return new WebhookSubscriptionRegistry(
            options,
            new WebhookSecretResolver(options),
            NullLogger<WebhookSubscriptionRegistry>.Instance);
    }

    private static WebhookOptions Options(params WebhookSubscriptionOptions[] subscriptions) => new()
    {
        MaxConcurrency = 2,
        Subscriptions = [.. subscriptions],
    };

    private static WebhookSubscriptionOptions Subscription(
        string id,
        string url,
        string secretRef,
        string? eventType) => new()
    {
        Id = id,
        Url = url,
        SigningSecretRef = secretRef,
        EventTypes = eventType is null ? null : [eventType],
    };

    private sealed record CapturedRequest(
        Uri Url,
        byte[] Body,
        string? ContentType,
        string? EventId,
        string? EventType,
        string? Timestamp,
        string? Signature);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpStatusCode> status) : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<CapturedRequest> _requests = [];

        public IReadOnlyList<CapturedRequest> Requests
        {
            get
            {
                lock (_lock)
                {
                    return [.. _requests];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            var captured = new CapturedRequest(
                request.RequestUri!,
                body,
                request.Content.Headers.ContentType?.MediaType,
                request.Headers.TryGetValues(WebhookHeaders.EventId, out var eventId) ? eventId.Single() : null,
                request.Headers.TryGetValues(WebhookHeaders.EventType, out var eventType) ? eventType.Single() : null,
                request.Headers.TryGetValues(WebhookHeaders.Timestamp, out var timestamp) ? timestamp.Single() : null,
                request.Headers.TryGetValues(WebhookHeaders.Signature, out var signature) ? signature.Single() : null);

            lock (_lock)
            {
                _requests.Add(captured);
            }

            return new HttpResponseMessage(status(request));
        }
    }

    private sealed class FakeHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
