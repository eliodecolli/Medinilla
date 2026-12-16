namespace Medinilla.RealTime.Redis;

public sealed record ReceivedMessage(string Queue, byte[] Payload);

public interface IReceiver : IDisposable
{
    Task<byte[]?> ReceiveAsync(string queue, CancellationToken ct = default);

    // One BLPOP over all queues. Returns which queue the item came from.
    Task<ReceivedMessage?> ReceiveAnyAsync(IReadOnlyList<string> queues, CancellationToken ct = default);
}
