using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess;

internal sealed class InMemoryOutboundCallQueue : IOutboundCallQueue
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedList<OutboundCall>> _queues = new(StringComparer.Ordinal);
    private readonly Channel<string> _ready = Channel.CreateUnbounded<string>();

    internal ChannelReader<string> ReadyReader => _ready.Reader;

    public Task EnqueueAsync(string chargerId, OutboundCall call, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_queues.TryGetValue(chargerId, out var queue))
            {
                queue = new LinkedList<OutboundCall>();
                _queues[chargerId] = queue;
            }

            queue.AddLast(call);
            _ready.Writer.TryWrite(chargerId);
        }

        return Task.CompletedTask;
    }

    public Task<OutboundCall?> TryDequeueAsync(string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_queues.TryGetValue(chargerId, out var queue))
            {
                return Task.FromResult<OutboundCall?>(null);
            }

            if (queue.Count == 0)
            {
                _queues.Remove(chargerId);
                return Task.FromResult<OutboundCall?>(null);
            }

            var call = queue.First!.Value;
            queue.RemoveFirst();
            if (queue.Count == 0)
            {
                _queues.Remove(chargerId);
            }

            return Task.FromResult<OutboundCall?>(call);
        }
    }

    public Task RequeueFrontAsync(string chargerId, OutboundCall call, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_queues.TryGetValue(chargerId, out var queue))
            {
                queue = new LinkedList<OutboundCall>();
                _queues[chargerId] = queue;
            }

            queue.AddFirst(call);
        }

        return Task.CompletedTask;
    }

    public Task<bool> HasPendingAsync(string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_queues.TryGetValue(chargerId, out var queue) && queue.Count > 0);
        }
    }

    public Task SignalReadyAsync(string chargerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _ready.Writer.TryWrite(chargerId);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<string> ListPendingChargersAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        List<string> snapshot;
        lock (_gate)
        {
            snapshot = _queues
                .Where(entry => entry.Value.Count > 0)
                .Select(entry => entry.Key)
                .ToList();
        }

        await Task.CompletedTask;
        foreach (var chargerId in snapshot)
        {
            ct.ThrowIfCancellationRequested();
            yield return chargerId;
        }
    }
}
