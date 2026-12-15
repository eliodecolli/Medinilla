using Medinilla.Core.SharedContracts.Comms;

namespace Medinilla.RealTime;

// Drains this WebApi instance's delivery channel and fans out to subscribers by routing key
// (the charger's client identifier). One consumer per WebApi instance; delivery is at-most-once.
public interface ISubscriptionReceiver : IAsyncDisposable
{
    void Start(string channel);

    // Last subscriber per charger wins: a reconnecting charger replaces its stale callback.
    void Subscribe(string routingKey, Guid connectionId, Func<QueuedMessageResponse, CancellationToken, Task> onMessage);

    // Unsubscribe only by the owning connection.
    void Unsubscribe(string routingKey, Guid connectionId);
}
