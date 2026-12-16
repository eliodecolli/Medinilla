using Medinilla.Core.Abstractions;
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
                case ChargerReadyMessage ready:
                {
                    var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);
                    logger.LogInformation("[ready]: charger {charger}", ready.ChargerId);
                    await router.DispatchReadyAsync(ready.ChargerId);
                    break;
                }

                case IngressMessage ingress:
                    await DispatchIngressAsync(scope.ServiceProvider, ingress.Envelope);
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

    private async Task DispatchIngressAsync(IServiceProvider scopedProvider, byte[] envelope)
    {
        logger.LogInformation("[ingress]: {len} bytes", envelope.Length);
        var request = QueuedMessageRequest.Parser.ParseFrom(envelope);
        var comms = request.Payload;

        if (comms is null)
        {
            logger.LogError("Dropping envelope without payload from {client}", request.ClientIdentifier);
            return;
        }

        var protocol = string.IsNullOrEmpty(comms.Protocol) ? OcppProtocols.Ocpp201 : comms.Protocol;
        var router = scopedProvider.GetRequiredKeyedService<IOcppCallRouter>(protocol);

        switch (comms.MessageType)
        {
            case CommsMessageType.OcppFrame:
                await router.HandleFrameAsync(new IngressFrame(
                    request.ClientIdentifier,
                    comms.ConnectionIdentifier,
                    request.RoutingKey,
                    comms.ConnectedAtUnixMs,
                    comms.Payload.ToByteArray()));
                break;

            case CommsMessageType.ClientConnect:
                await router.HandleConnectAsync(
                    request.ClientIdentifier,
                    new ChargerConnection(
                        request.RoutingKey,
                        comms.ConnectionIdentifier,
                        comms.ConnectedAtUnixMs));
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
