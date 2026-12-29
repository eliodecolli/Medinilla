using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Core;

public sealed class CoreMessageDispatcher(
    IServiceProvider serviceProvider,
    ILogger<CoreMessageDispatcher> logger)
{
    public async Task DispatchAsync(CoreMessage message)
    {
        try
        {
            using var scope = serviceProvider.CreateScope();

            switch (message)
            {
                case WorkQueueMessage work:
                    await DispatchWorkQueueAsync(scope.ServiceProvider, work.Envelope);
                    break;

                default:
                    logger.LogWarning(
                        "Dropping unsupported core message type {type}",
                        message.GetType().Name);
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "InterfaceComms: error dispatching {messageType}", message.GetType().Name);
        }
    }

    private async Task DispatchWorkQueueAsync(IServiceProvider scopedProvider, byte[] envelope)
    {
        logger.LogInformation("[work-queue]: {len} bytes", envelope.Length);
        var request = QueuedMessageRequest.Parser.ParseFrom(envelope);

        if (request.CredentialRequest is not null)
        {
            var handler = scopedProvider.GetRequiredService<RedisCredentialRequestHandler>();
            await handler.HandleAsync(request);
            return;
        }

        if (request.KeyLoginReport is not null)
        {
            var rotations = scopedProvider.GetService<IChargerCredentialRotationService>();
            if (rotations is not null)
            {
                await rotations.PromotePendingKeyAsync(
                    request.ClientIdentifier,
                    request.KeyLoginReport.KeyVersion);
            }
            return;
        }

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

        var router = scopedProvider.GetKeyedService<IOcppCallRouter>(protocol);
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

            case CommsMessageType.ClientConnect:
                logger.LogDebug(
                    "Ignoring legacy ClientConnect for {client} on {routingKey}",
                    request.ClientIdentifier,
                    request.RoutingKey);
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
