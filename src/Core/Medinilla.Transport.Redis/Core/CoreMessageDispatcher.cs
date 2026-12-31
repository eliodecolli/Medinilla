using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Core;

public sealed class CoreMessageDispatcher(
    IServiceProvider serviceProvider,
    ILogger<CoreMessageDispatcher> logger)
{
    public async Task DispatchAsync(QueuedMessageRequest request)
    {
        try
        {
            using var scope = serviceProvider.CreateScope();

            if (request.CredentialRequest is not null)
            {
                await scope.ServiceProvider
                    .GetRequiredService<RedisCredentialRequestHandler>()
                    .HandleAsync(request);
                return;
            }

            if (request.KeyLoginReport is not null)
            {
                await scope.ServiceProvider
                    .GetRequiredService<KeyLoginReportHandler>()
                    .HandleAsync(request);
                return;
            }

            await scope.ServiceProvider
                .GetRequiredService<OcppCommsHandler>()
                .HandleAsync(request);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "InterfaceComms: error dispatching message from {client}",
                request.ClientIdentifier);
        }
    }
}
