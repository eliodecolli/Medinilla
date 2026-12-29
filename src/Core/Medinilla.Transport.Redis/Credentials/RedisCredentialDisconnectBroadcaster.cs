using Google.Protobuf;
using Medinilla.Transport.Redis.Comms;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Credentials;

internal sealed class RedisCredentialDisconnectBroadcaster(ISubscriber subscriber) : ICredentialDisconnectBroadcaster
{
    public async Task PublishAsync(string chargerId, bool revoked, CancellationToken ct = default)
    {
        var message = new ChargerCredentialDisconnect
        {
            ClientIdentifier = chargerId,
            Revoked = revoked,
        };

        await subscriber.PublishAsync(
            RedisChannel.Literal(RedisCredentialKeys.DisconnectChannel),
            message.ToByteArray()).WaitAsync(ct);
    }
}
