using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Comms;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class RedisChargerCredentialLoginReporter(
    IMessagePublisher publisher,
    IInstanceIdentifier instance,
    RedisTransportOptions options) : IChargerCredentialLoginReporter
{
    public async Task ReportPendingKeyLoginAsync(
        string chargerId,
        int keyVersion,
        CancellationToken ct = default)
    {
        var envelope = new QueuedMessageRequest
        {
            ClientIdentifier = chargerId,
            RoutingKey = instance.RoutingKey,
            KeyLoginReport = new ChargerKeyLoginReport
            {
                KeyVersion = keyVersion,
            },
        };

        await publisher.PublishAsync(options.WorkQueue, envelope.ToByteArray(), ct);
    }
}
