namespace Medinilla.Transport.Redis.Core;

public abstract record CoreMessage;

public sealed record WorkQueueMessage(byte[] Envelope) : CoreMessage;

public interface ICoreMessageSource
{
    // Yields work queue envelopes. Null means nothing arrived within the backend's wait time.
    // Called by a single loop, so it does not need to be thread-safe.
    Task<CoreMessage?> ReceiveAsync(CancellationToken ct);
}
