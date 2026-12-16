using Medinilla.Core.Abstractions.Sequencing;

namespace Medinilla.Transport.InProcess.Tests.Contracts;

public class InMemoryOutboundCallQueueContractShould : OutboundCallQueueContract
{
    private InMemoryOutboundCallQueue? _queue;

    protected override Task<IOutboundCallQueue?> CreateQueueAsync()
    {
        _queue = new InMemoryOutboundCallQueue();
        return Task.FromResult<IOutboundCallQueue?>(_queue);
    }

    protected override async Task<IReadOnlyList<string>> DrainReadySignalsAsync(IReadOnlyCollection<string> chargerIds)
    {
        if (_queue is null)
        {
            return [];
        }

        var wanted = chargerIds.ToHashSet(StringComparer.Ordinal);
        var found = new List<string>();
        var left = new List<string>();

        while (_queue.ReadyReader.TryRead(out var chargerId))
        {
            if (wanted.Contains(chargerId))
            {
                found.Add(chargerId);
            }
            else
            {
                left.Add(chargerId);
            }
        }

        foreach (var chargerId in left)
        {
            await _queue.SignalReadyAsync(chargerId);
        }

        return found;
    }

    protected override Task CleanupAsync(IReadOnlyCollection<string> chargerIds) => Task.CompletedTask;
}
