using Medinilla.Core.Interfaces;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Types;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.RealTime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text;

namespace Medinilla.Core.Service.Communication;

internal sealed class CoreInterfaceCommunication(
    IServiceProvider serviceProvider,
    IReceiver receiver,
    ILogger<CoreInterfaceCommunication> logger,
    CommunicationSettings settings)
    : IInterfaceCommunication
{
    public async Task Run(CancellationToken ct)
    {
        logger.LogInformation("Started core service...");

        var swap = false;
        while (!ct.IsCancellationRequested)
        {
            var queues = swap
                ? new[] { OcppSequencing.ReadyQueue, settings.RequestQueue }
                : new[] { settings.RequestQueue, OcppSequencing.ReadyQueue };
            swap = !swap;

            try
            {
                var message = await receiver.ReceiveAnyAsync(queues, ct);
                if (message is null)
                {
                    continue;
                }

                logger.LogInformation("[{queue}]: {len} bytes", message.Queue, message.Payload.Length);

                _ = Task.Run(() => DispatchAsync(message));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "InterfaceComms: error receiving from {queues}", string.Join(", ", queues));
            }
        }
    }

    private async Task DispatchAsync(ReceivedMessage message)
    {
        try
        {
            using var scope = serviceProvider.CreateScope();
            var router = scope.ServiceProvider.GetRequiredService<IOcppCallRouter>();

            if (message.Queue == OcppSequencing.ReadyQueue)
            {
                var chargerId = Encoding.UTF8.GetString(message.Payload);
                await router.DispatchReadyAsync(chargerId);
                return;
            }

            var request = QueuedMessageRequest.Parser.ParseFrom(message.Payload);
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
                        request.ResponseQueue,
                        comms.Payload.ToByteArray()));
                    break;

                case CommsMessageType.ClientConnect:
                    await router.HandleConnectAsync(request.ClientIdentifier, comms.ConnectionIdentifier);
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
        catch (Exception ex)
        {
            logger.LogError(ex, "InterfaceComms: error dispatching item from {queue}", message.Queue);
        }
    }
}
