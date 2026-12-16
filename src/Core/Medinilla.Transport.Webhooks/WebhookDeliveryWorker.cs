using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Webhooks.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Webhooks;

internal sealed class WebhookDeliveryWorker(
    IChargerEventFeed feed,
    WebhookOptions options,
    WebhookDeliveryProcessor processor,
    ILogger<WebhookDeliveryWorker> logger) : BackgroundService
{
    private readonly int _batchSize = Math.Max(1, options.ReadBatchSize);
    private readonly int _errorBackoffMilliseconds = Math.Max(1, options.ErrorBackoffSeconds * 1000);
    private readonly int _idleReadDelayMilliseconds = Math.Max(1, options.IdleReadDelayMilliseconds);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Webhook delivery worker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<FeedEntry> entries;

            try
            {
                entries = await feed
                    .ReadAsync(_batchSize, stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Feed unavailability must not produce a hot retry loop.
                logger.LogError(ex, "Could not read webhook events. Backing off.");
                await DelayAsync(_errorBackoffMilliseconds, stoppingToken).ConfigureAwait(false);
                continue;
            }

            if (entries.Count == 0)
            {
                await DelayAsync(_idleReadDelayMilliseconds, stoppingToken).ConfigureAwait(false);
                continue;
            }

            foreach (var entry in entries)
            {
                if (stoppingToken.IsCancellationRequested) break;

                try
                {
                    await processor.ProcessAsync(entry, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Leave the entry pending for recovery.
                    break;
                }
                catch (Exception ex)
                {
                    // Leave the entry pending; the durable retry/recovery phase will
                    // decide how to replay it.
                    logger.LogError(
                        ex,
                        "Unexpected failure while processing webhook feed entry {EntryId}. Leaving it pending.",
                        entry.Id);
                }
            }
        }

        logger.LogInformation("Webhook delivery worker stopped.");
    }

    private static async Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }
}
