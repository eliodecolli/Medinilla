namespace Medinilla.Core.Abstractions.Events;

public sealed record FeedEntry(string Id, byte[] Payload);
public interface IChargerEventFeed
{
    // Returns an empty list when nothing is waiting.
    Task<IReadOnlyList<FeedEntry>> ReadAsync(int max, CancellationToken ct = default);
    Task AcknowledgeAsync(string id, CancellationToken ct = default);
}
