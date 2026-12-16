namespace Medinilla.Core.Abstractions.Sequencing;

// FIFO per charger.
public interface IOutboundCallQueue
{
    // Stores the call and signals readiness in one step, so a stored call is never left
    // without a signal.
    Task EnqueueAsync(string chargerId, OutboundCall call, CancellationToken ct = default);

    // Returns null when empty. A corrupt item is dropped, logged and reported as null.
    Task<OutboundCall?> TryDequeueAsync(string chargerId, CancellationToken ct = default);

    // Puts the call back at the head.
    Task RequeueFrontAsync(string chargerId, OutboundCall call, CancellationToken ct = default);

    Task<bool> HasPendingAsync(string chargerId, CancellationToken ct = default);

    // Makes ICoreMessageSource on some replica yield a ChargerReadyMessage for this
    // charger. Duplicate signals are allowed.
    Task SignalReadyAsync(string chargerId, CancellationToken ct = default);

    // Chargers whose queue has items. May include extras; the caller filters them.
    IAsyncEnumerable<string> ListPendingChargersAsync(CancellationToken ct = default);
}
