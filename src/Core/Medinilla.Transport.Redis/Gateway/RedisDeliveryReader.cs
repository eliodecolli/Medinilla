using Google.Protobuf;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Gateway;

public sealed class RedisDeliveryReader(
    IReceiver receiver,
    IInstanceIdentifier instance,
    IChargerConnections connections,
    CredentialRequestTracker credentialRequests,
    ILogger<RedisDeliveryReader> logger)
{
    public async Task<bool> ReadOnceAsync(CancellationToken ct)
    {
        var raw = await receiver.ReceiveAsync(instance.RoutingKey, ct);
        if (raw is null)
        {
            return false;
        }

        QueuedMessageResponse response;
        try
        {
            response = QueuedMessageResponse.Parser.ParseFrom(raw);
        }
        catch (InvalidProtocolBufferException)
        {
            logger.LogWarning("Malformed QueuedMessageResponse dropped");
            return true;
        }

        if (response.CredentialReply is not null)
        {
            credentialRequests.Complete(response.CredentialReply);
            return true;
        }

        if (response.Payload is null)
        {
            logger.LogWarning("QueuedMessageResponse without payload dropped");
            return true;
        }

        // Fault-only continuation: a throwing delivery logs without stalling the loop.
        // The try/catch covers the synchronous part, which throws before there is
        // any task to attach a continuation to.
        try
        {
            _ = connections.SendAsync(
                response.ClientIdentifier,
                response.Payload.ConnectionIdentifier,
                response.Payload.Payload.ToByteArray(),
                ct).ContinueWith(
                    t => logger.LogError(t.Exception!, "Subscriber for {ClientId} threw", response.ClientIdentifier),
                    TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Subscriber for {ClientId} threw", response.ClientIdentifier);
        }

        return true;
    }
}
