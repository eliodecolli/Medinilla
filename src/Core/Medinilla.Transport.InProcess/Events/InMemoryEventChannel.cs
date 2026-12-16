using System.Threading.Channels;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Transport.InProcess;

internal sealed class InMemoryEventChannel : IChargerEventPublisher, IChargerEventFeed
{
    private const int Capacity = 10_000;

    private readonly Channel<FeedEntry> _channel;
    private readonly object _writeGate = new();
    private readonly ILogger<InMemoryEventChannel> _logger;

    public InMemoryEventChannel()
        : this(NullLogger<InMemoryEventChannel>.Instance)
    {
    }

    public InMemoryEventChannel(ILogger<InMemoryEventChannel> logger)
    {
        _logger = logger;
        _channel = Channel.CreateBounded<FeedEntry>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
        });
    }

    public Task PublishAsync(MedinillaHttpEvent httpEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpEvent);
        cancellationToken.ThrowIfCancellationRequested();

        var entry = new FeedEntry(Guid.NewGuid().ToString("N"), httpEvent.ToByteArray());
        var dropped = false;

        lock (_writeGate)
        {
            if (_channel.Reader.Count >= Capacity)
            {
                dropped = true;
            }
            else
            {
                _channel.Writer.TryWrite(entry);
            }
        }

        if (dropped)
        {
            _logger.LogWarning(
                "Dropping webhook event {EventType} {EventId}; the in-process event channel is full.",
                httpEvent.EventType,
                httpEvent.EventId);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FeedEntry>> ReadAsync(int max, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (max <= 0)
        {
            return Task.FromResult<IReadOnlyList<FeedEntry>>([]);
        }

        var entries = new List<FeedEntry>();
        while (entries.Count < max && _channel.Reader.TryRead(out var entry))
        {
            entries.Add(entry);
        }

        return Task.FromResult<IReadOnlyList<FeedEntry>>(entries);
    }

    public Task AcknowledgeAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
}
