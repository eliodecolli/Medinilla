namespace Medinilla.Core.Interfaces.Sequencing;

// Redis behaviour for each member is fixed in docs/ocpp-redis-queue-parallel-plan.md (M0).
public interface IOcppCallSequencer
{
    Task<bool> TryActivateInboundAsync(string chargerId, ActiveCall call, CancellationToken ct = default);

    Task EnqueueOutboundAsync(string chargerId, OutboundCall call, CancellationToken ct = default);

    Task<OutboundCall?> TryClaimNextOutboundAsync(string chargerId, string connectionId, CancellationToken ct = default);

    Task<ActiveCall?> GetActiveAsync(CallDirection direction, string chargerId, CancellationToken ct = default);

    // True only if this call cleared the key.
    Task<bool> ReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default);

    Task SignalReadyAsync(string chargerId, CancellationToken ct = default);

    IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ScanActiveAsync(CallDirection direction, CancellationToken ct = default);

    // Chargers with queued outbound calls and no active outbound call.
    IAsyncEnumerable<string> ScanStrandedOutboundAsync(CancellationToken ct = default);
}
