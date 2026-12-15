using Google.Protobuf;
using Medinilla.Core.SharedContracts.Comms;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Medinilla.RealTime.Redis;

internal sealed class RedisSubscriptionReceiver(
    IReceiver receiver,
    ILogger<RedisSubscriptionReceiver> logger) : ISubscriptionReceiver
{
    private sealed class Subscriber(Guid connectionId, Func<QueuedMessageResponse, CancellationToken, Task> onMessage)
    {
        public Guid ConnectionId { get; } = connectionId;
        public Func<QueuedMessageResponse, CancellationToken, Task> OnMessage { get; } = onMessage;
    }

    private readonly ConcurrentDictionary<string, Subscriber> _subscribers = new();

    private string? _channelName;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public void Start(string channel)
    {
        if (_cts is not null) return;

        _channelName = channel;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => DispatchLoop(_cts.Token), CancellationToken.None);

        logger.LogInformation("Subscription receiver listening on {Channel}", channel);
    }

    // Last subscriber wins: a reconnecting charger replaces its own stale callback.
    public void Subscribe(string routingKey, Guid connectionId, Func<QueuedMessageResponse, CancellationToken, Task> onMessage)
    {
        var subscriber = new Subscriber(connectionId, onMessage);
        _subscribers.AddOrUpdate(routingKey, subscriber, (_, _) => subscriber);
    }

    // A stale connection's teardown must not remove its successor's callback.
    public void Unsubscribe(string routingKey, Guid connectionId)
    {
        if (_subscribers.TryGetValue(routingKey, out var subscriber) && subscriber.ConnectionId == connectionId)
        {
            _subscribers.TryRemove(KeyValuePair.Create(routingKey, subscriber));
        }
    }

    // One BLPOP at a time. Subscribers are invoked without awaiting — ordering per
    // routing key is the WebSocketDigestionService's job, not this loop's.
    private async Task DispatchLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            byte[]? raw;
            try
            {
                raw = await receiver.ReceiveAsync(_channelName!, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (raw is null) continue;

            QueuedMessageResponse response;
            try
            {
                response = QueuedMessageResponse.Parser.ParseFrom(raw);
            }
            catch (InvalidProtocolBufferException)
            {
                logger.LogWarning("Malformed QueuedMessageResponse dropped");
                continue;
            }

            if (!_subscribers.TryGetValue(response.ClientIdentifier, out var subscriber))
            {
                logger.LogWarning("No subscriber for {ClientId} — dropping", response.ClientIdentifier);
                continue;
            }

            // Fault-only continuation: a throwing subscriber logs without stalling the loop.
            // The try/catch covers the synchronous part, which throws before there is
            // any task to attach a continuation to.
            try
            {
                _ = subscriber.OnMessage(response, ct).ContinueWith(
                    t => logger.LogError(t.Exception!, "Subscriber for {ClientId} threw", response.ClientIdentifier),
                    TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Subscriber for {ClientId} threw", response.ClientIdentifier);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();

        if (_loop is not null)
        {
            try
            {
                await _loop;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts?.Dispose();
        _cts = null;
    }
}
