using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.Service.Types;
using Medinilla.RealTime.Redis;
using System.Text;

namespace Medinilla.Core.Service.Communication;

internal sealed class RedisCoreMessageSource(
    IReceiver receiver,
    CommunicationSettings settings) : ICoreMessageSource
{
    private bool _swap;

    public async Task<CoreMessage?> ReceiveAsync(CancellationToken ct)
    {
        var queues = _swap
            ? new[] { RedisOcppKeys.ReadyQueue, settings.IngressChannel }
            : new[] { settings.IngressChannel, RedisOcppKeys.ReadyQueue };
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
