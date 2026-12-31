using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Core;

internal sealed class OcppCommsHandler(
    IServiceProvider services,
    ILogger<OcppCommsHandler> logger)
{
    public async Task HandleAsync(QueuedMessageRequest request)
    {
        var comms = request.Payload;

        if (comms is null)
        {
            logger.LogError("Dropping envelope without payload from {client}", request.ClientIdentifier);
            return;
        }

        var protocol = comms.Protocol;
        if (string.IsNullOrEmpty(protocol))
        {
            logger.LogError(
                "Dropping envelope with empty protocol from {client}",
                request.ClientIdentifier);
            return;
        }

        var router = services.GetKeyedService<IOcppCallRouter>(protocol);
        if (router is null)
        {
            logger.LogError(
                "Dropping envelope for {client}: no router registered for protocol '{protocol}'",
                request.ClientIdentifier,
                protocol);
            return;
        }

        switch (comms.MessageType)
        {
            case CommsMessageType.OcppFrame:
                await router.HandleFrameAsync(new IngressFrame(
                    request.ClientIdentifier,
                    comms.ConnectionIdentifier,
                    request.RoutingKey,
                    comms.Payload.ToByteArray()));
                break;

            case CommsMessageType.ClientDisconnect:
                await router.HandleDisconnectAsync(request.ClientIdentifier, comms.ConnectionIdentifier);
                break;

            default:
                logger.LogWarning(
                    "Dropping unsupported message type {type} from {client}",
                    comms.MessageType,
                    request.ClientIdentifier);
                break;
        }
    }
}
