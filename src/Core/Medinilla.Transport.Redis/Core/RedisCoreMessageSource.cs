using Medinilla.RealTime.Redis;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisCoreMessageSource(
    IReceiver receiver,
    RedisTransportOptions options) : ICoreMessageSource
{
    public async Task<CoreMessage?> ReceiveAsync(CancellationToken ct)
    {
        var envelope = await receiver.ReceiveAsync(options.WorkQueue, ct);

        return envelope is null ? null : new WorkQueueMessage(envelope);
    }
}
