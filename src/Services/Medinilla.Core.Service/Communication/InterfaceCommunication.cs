using Medinilla.Core.Abstractions;
﻿using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Service.Communication;

internal sealed class CoreInterfaceCommunication(
    IServiceProvider serviceProvider,
    ICoreMessageSource messageSource,
    ILogger<CoreInterfaceCommunication> logger)
    : IInterfaceCommunication
{
    public async Task Run(CancellationToken ct)
    {
        logger.LogInformation("Started core service...");

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var message = await messageSource.ReceiveAsync(ct);
                if (message is null)
                {
                    continue;
                }

                _ = Task.Run(() => DispatchAsync(message));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "InterfaceComms: error receiving from core message source");
            }
        }
    }

    private async Task DispatchAsync(CoreMessage message)
    {
        try
        {
            using var scope = serviceProvider.CreateScope();
            var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);

            switch (message)
            {
                case ChargerReadyMessage ready:
                    logger.LogInformation("[ready]: charger {charger}", ready.ChargerId);
                    await router.DispatchReadyAsync(ready.ChargerId);
                    break;

                case IngressMessage ingress:
                    await DispatchIngressAsync(router, ingress.Envelope);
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

    private async Task DispatchIngressAsync(IOcppCallRouter router, byte[] envelope)
    {
        logger.LogInformation("[ingress]: {len} bytes", envelope.Length);
        var request = QueuedMessageRequest.Parser.ParseFrom(envelope);
        var comms = request.Payload;

        if (comms is null)
        {
            logger.LogError("Dropping envelope without payload from {client}", request.ClientIdentifier);
            return;
        }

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
