namespace Medinilla.RealTime.Redis;

public interface IReceiver : IDisposable
{
    Task<byte[]?> ReceiveAsync(string queue, CancellationToken ct = default);
}
