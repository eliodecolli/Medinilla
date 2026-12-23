using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisWorkQueueWorker(
    ICoreMessageSource messageSource,
    CoreMessageDispatcher dispatcher,
    ILogger<RedisWorkQueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Started core service...");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var message = await messageSource.ReceiveAsync(stoppingToken);
                if (message is null)
                {
                    continue;
                }

                _ = Task.Run(() => dispatcher.DispatchAsync(message));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "InterfaceComms: error receiving from core message source");
            }
        }
    }
}
