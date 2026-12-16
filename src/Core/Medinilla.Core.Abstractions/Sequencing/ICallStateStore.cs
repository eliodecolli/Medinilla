namespace Medinilla.Core.Abstractions.Sequencing;

public interface ICallStateStore
{
    // Stores at most one call per (direction, charger). Sets only when empty, and the
    // value must expire on its own after OcppSequencing.ActiveKeyTtl.
    Task<bool> TryAcquireAsync(CallDirection direction, string chargerId, ActiveCall call, CancellationToken ct = default);

    // Applies only when the current value equals expected (message id and connection id),
    // atomically against other replicas. A successful replace resets the expiry.
    Task<bool> TryReplaceAsync(CallDirection direction, string chargerId, ActiveCall expected, ActiveCall replacement, CancellationToken ct = default);

    Task<ActiveCall?> GetAsync(CallDirection direction, string chargerId, CancellationToken ct = default);

    // Clears only when the current value equals expected (message id and connection id),
    // atomically against other replicas.
    Task<bool> TryReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default);

    // Age is measured from the last acquire or replace.
    IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ListAsync(CallDirection direction, CancellationToken ct = default);
}
