namespace Medinilla.Transport.Redis.Messaging;

public interface IReceiver : IDisposable
{
    Task<byte[]?> ReceiveAsync(string queue, CancellationToken ct = default);
}
