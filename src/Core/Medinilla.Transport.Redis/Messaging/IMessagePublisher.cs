namespace Medinilla.Transport.Redis.Messaging;

// A channel is an opaque logical name; each backend maps it to its own thing (a Redis list key today).
// Delivery is at-most-once with no ack.
public interface IMessagePublisher : IDisposable
{
    Task PublishAsync(string channel, byte[] payload, CancellationToken ct = default);
}
