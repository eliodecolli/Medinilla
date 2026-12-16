using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Webhooks.Configuration;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Webhooks;

public sealed class WebhookDeliveryProcessor(
    IChargerEventFeed feed,
    WebhookDispatcher dispatcher,
    ILogger<WebhookDeliveryProcessor> logger)
{
    public async Task ProcessAsync(FeedEntry entry, CancellationToken ct)
    {
        var body = entry.Payload;

        if (body.Length == 0)
        {
            logger.LogError(
                "Webhook feed entry {EntryId} has no payload. Leaving it pending.",
                entry.Id);
            return;
        }

        MedinillaHttpEvent httpEvent;

        try
        {
            httpEvent = MedinillaHttpEvent.Parser.ParseFrom(body);
        }
        catch (InvalidProtocolBufferException ex)
        {
            logger.LogError(
                ex,
                "Webhook feed entry {EntryId} is not a valid MedinillaHttpEvent. Leaving it pending.",
                entry.Id);
            return;
        }

        if (string.IsNullOrWhiteSpace(httpEvent.EventId) ||
            string.IsNullOrWhiteSpace(httpEvent.EventType))
        {
            logger.LogError(
                "Webhook feed entry {EntryId} is missing EventId or EventType. Leaving it pending.",
                entry.Id);
            return;
        }

        var result = await dispatcher
            .DispatchAsync(httpEvent, body, ct)
            .ConfigureAwait(false);

        if (result.HasFailures)
        {
            // Deliberately do not acknowledge: acknowledging here without the agreed
            // durable handoff would lose the failed deliveries permanently.
            logger.LogError(
                "Webhook event {EventType} {EventId} had {Failed} failed delivery target(s) out of {Matched}. " +
                "Feed entry {EntryId} remains pending because durable retry is not implemented yet.",
                httpEvent.EventType,
                httpEvent.EventId,
                result.Failed,
                result.Matched,
                entry.Id);
            return;
        }

        await feed.AcknowledgeAsync(entry.Id, ct).ConfigureAwait(false);

        logger.LogDebug(
            "Acknowledged webhook event {EventType} {EventId} feed entry {EntryId}.",
            httpEvent.EventType,
            httpEvent.EventId,
            entry.Id);
    }
}
