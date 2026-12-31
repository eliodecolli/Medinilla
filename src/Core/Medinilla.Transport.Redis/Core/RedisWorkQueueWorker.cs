using Google.Protobuf;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisWorkQueueWorker(
    IReceiver receiver,
    RedisTransportOptions options,
    CoreMessageDispatcher dispatcher,
    ILogger<RedisWorkQueueWorker> logger) : BackgroundService
{
    internal const int GateLimit = 100;
    private readonly SemaphoreSlim Gate = new SemaphoreSlim(GateLimit, GateLimit);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Started Redis Work Queue worker...");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Gate.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            
            try
            {
                var envelope = await receiver.ReceiveAsync(options.WorkQueue, stoppingToken);
                if (envelope is null)
                {
                    Gate.Release();
                    continue;
                }

                logger.LogInformation("[work-queue]: {len} bytes", envelope.Length);
                var request = QueuedMessageRequest.Parser.ParseFrom(envelope);

                _ = Task.Run(async () => {
                    try
                    {
                        await dispatcher.DispatchAsync(request);
                    }
                    finally
                    {
                        Gate.Release();
                    }
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                Gate.Release();
                break;
            }
            catch (InvalidProtocolBufferException ex)
            {
                Gate.Release();
                logger.LogError(ex, "Dropping malformed work queue envelope");
            }
            catch (Exception ex)
            {
                Gate.Release();
                logger.LogError(ex, "InterfaceComms: error receiving work queue message");
            }
        }

        for (int i = 0; i < GateLimit; i++)
        {
            await Gate.WaitAsync();
        }
    }
}
