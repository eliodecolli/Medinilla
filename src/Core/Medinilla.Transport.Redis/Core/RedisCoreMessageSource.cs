using Medinilla.RealTime.Redis;
using System.Text;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisCoreMessageSource(
    IReceiver receiver,
    RedisTransportOptions options) : ICoreMessageSource
{
    private bool _swap;

    public async Task<CoreMessage?> ReceiveAsync(CancellationToken ct)
    {
        var queues = _swap
            ? new[] { RedisOcppKeys.ReadyQueue, options.IngressChannel }
            : new[] { options.IngressChannel, RedisOcppKeys.ReadyQueue };
        _swap = !_swap;

        var message = await receiver.ReceiveAnyAsync(queues, ct);

        if (message is null)
        {
            return null;
        }

        return message.Queue == RedisOcppKeys.ReadyQueue
            ? new ChargerReadyMessage(Encoding.UTF8.GetString(message.Payload))
            : new IngressMessage(message.Payload);
    }
}
