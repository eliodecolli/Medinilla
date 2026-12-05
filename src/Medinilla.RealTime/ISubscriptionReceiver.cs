using Medinilla.Core.SharedContracts.Comms;

namespace Medinilla.RealTime;

/// <summary>
/// Drains the single per-instance response queue and fans out to subscribers by
/// routing key (the charger's client identifier).
/// </summary>
public interface ISubscriptionReceiver : IAsyncDisposable
{
    void Start(string queueName);

    /// <summary>Last subscriber wins: a reconnecting charger replaces its stale callback.</summary>
    void Subscribe(string routingKey, Guid connectionId, Func<QueuedMessageResponse, CancellationToken, Task> onMessage);

    /// <summary>No-op unless <paramref name="connectionId"/> still owns the subscription.</summary>
    void Unsubscribe(string routingKey, Guid connectionId);
}
