using Google.Protobuf;
using Medinilla.Core.SharedContracts.Comms;

namespace Medinilla.RealTime.Tests.Contracts;

public abstract class DeliveryContract : IAsyncLifetime
{
    private readonly List<string> _channels = [];

    protected abstract Task<IMessagePublisher?> CreatePublisherAsync();

    protected abstract Task<ISubscriptionReceiver?> CreateReceiverAsync();

    protected abstract Task CleanupAsync(IReadOnlyCollection<string> channels);

    protected string NewChannel()
    {
        var channel = $"contract-delivery-{Guid.NewGuid():N}";
        _channels.Add(channel);
        return channel;
    }

    protected static string NewChargerId() => $"contract-charger-{Guid.NewGuid():N}";

    public Task InitializeAsync() => Task.CompletedTask;

    public virtual Task DisposeAsync() => CleanupAsync(_channels);

    private static byte[] Message(string chargerId, byte[] payload)
        => new QueuedMessageResponse
        {
            ClientIdentifier = chargerId,
            Payload = new Comms
            {
                MessageType = CommsMessageType.OcppFrame,
                ClientIdentifier = chargerId,
                Payload = ByteString.CopyFrom(payload),
                ConnectionIdentifier = Guid.NewGuid().ToString(),
                ConnectedAtUnixMs = 1_730_000_000_000,
            },
        }.ToByteArray();

    [Fact]
    public async Task PublishedMessageReachesTheSubscriberForItsCharger()
    {
        var publisher = await CreatePublisherAsync();
        var receiver = await CreateReceiverAsync();
        if (publisher is null || receiver is null) return;

        using var _ = publisher;
        await using var __ = receiver;

        var channel = NewChannel();
        var charger = NewChargerId();
        var payload = "[3,\"m-1\",{}]"u8.ToArray();
        var delivered = new TaskCompletionSource<QueuedMessageResponse>();

        receiver.Start(channel);
        receiver.Subscribe(charger, Guid.NewGuid(), (response, _) =>
        {
            delivered.TrySetResult(response);
            return Task.CompletedTask;
        });

        await publisher.PublishAsync(channel, Message(charger, payload));

        var message = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(charger, message.ClientIdentifier);
        Assert.Equal(payload, message.Payload.Payload.ToByteArray());
    }

    [Fact]
    public async Task LastSubscriberWins()
    {
        var publisher = await CreatePublisherAsync();
        var receiver = await CreateReceiverAsync();
        if (publisher is null || receiver is null) return;

        using var _ = publisher;
        await using var __ = receiver;

        var channel = NewChannel();
        var charger = NewChargerId();
        var deliveries = 0;
        var delivered = new TaskCompletionSource();

        receiver.Start(channel);
        receiver.Subscribe(charger, Guid.NewGuid(), (_, _) =>
        {
            Interlocked.Increment(ref deliveries);
            return Task.CompletedTask;
        });
        receiver.Subscribe(charger, Guid.NewGuid(), (_, _) =>
        {
            Interlocked.Increment(ref deliveries);
            delivered.TrySetResult();
            return Task.CompletedTask;
        });

        await publisher.PublishAsync(channel, Message(charger, [1, 2, 3]));

        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        Assert.Equal(1, Volatile.Read(ref deliveries));
    }

    [Fact]
    public async Task UnsubscribeByNonOwnerIsIgnored()
    {
        var publisher = await CreatePublisherAsync();
        var receiver = await CreateReceiverAsync();
        if (publisher is null || receiver is null) return;

        using var _ = publisher;
        await using var __ = receiver;

        var channel = NewChannel();
        var charger = NewChargerId();
        var delivered = new TaskCompletionSource();

        receiver.Start(channel);
        receiver.Subscribe(charger, Guid.NewGuid(), (_, _) =>
        {
            delivered.TrySetResult();
            return Task.CompletedTask;
        });

        receiver.Unsubscribe(charger, Guid.NewGuid());
        await publisher.PublishAsync(channel, Message(charger, [1, 2, 3]));

        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task UnsubscribeByOwnerStopsDelivery()
    {
        var publisher = await CreatePublisherAsync();
        var receiver = await CreateReceiverAsync();
        if (publisher is null || receiver is null) return;

        using var _ = publisher;
        await using var __ = receiver;

        var channel = NewChannel();
        var charger = NewChargerId();
        var owner = Guid.NewGuid();
        var deliveries = 0;
        var first = new TaskCompletionSource();

        receiver.Start(channel);
        receiver.Subscribe(charger, owner, (_, _) =>
        {
            Interlocked.Increment(ref deliveries);
            first.TrySetResult();
            return Task.CompletedTask;
        });

        await publisher.PublishAsync(channel, Message(charger, [1]));
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));

        receiver.Unsubscribe(charger, owner);
        await publisher.PublishAsync(channel, Message(charger, [2]));
        await Task.Delay(300);

        Assert.Equal(1, Volatile.Read(ref deliveries));
    }

    [Fact]
    public async Task PayloadBytesRoundTripUnchanged()
    {
        var publisher = await CreatePublisherAsync();
        var receiver = await CreateReceiverAsync();
        if (publisher is null || receiver is null) return;

        using var _ = publisher;
        await using var __ = receiver;

        var channel = NewChannel();
        var charger = NewChargerId();
        var payload = new byte[] { 0, 1, 2, 127, 128, 254, 255 };
        var delivered = new TaskCompletionSource<QueuedMessageResponse>();

        receiver.Start(channel);
        receiver.Subscribe(charger, Guid.NewGuid(), (response, _) =>
        {
            delivered.TrySetResult(response);
            return Task.CompletedTask;
        });

        await publisher.PublishAsync(channel, Message(charger, payload));

        var message = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(payload, message.Payload.Payload.ToByteArray());
    }
}
