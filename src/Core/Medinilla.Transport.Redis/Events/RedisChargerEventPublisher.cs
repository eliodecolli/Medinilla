using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Redis.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Events;

// Publishes completed event wrappers to the Redis events stream; the protobuf is the payload verbatim.
internal sealed class RedisChargerEventPublisher(
    IServiceProvider serviceProvider,
    RedisTransportOptions options,
    ILogger<RedisChargerEventPublisher> logger) : IChargerEventPublisher
{
    private readonly string _stream = options.Events.Stream;

    private readonly string _payloadField = options.Events.PayloadField;

    public async Task PublishAsync(
        MedinillaHttpEvent httpEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpEvent);

        var multiplexer = serviceProvider.GetRequiredKeyedService<ConnectionMultiplexer>(
            RedisUtils.ProducerConnectionMultiplexer);

        var database = multiplexer.GetDatabase();
        var payload = httpEvent.ToByteArray();

        await database
            .StreamAddAsync(_stream, _payloadField, payload)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        logger.LogDebug(
            "Accepted webhook event {EventType} {EventId} into stream {Stream}.",
            httpEvent.EventType,
            httpEvent.EventId,
            _stream);
    }
}
