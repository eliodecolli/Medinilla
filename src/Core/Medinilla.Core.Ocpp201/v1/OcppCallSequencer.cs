using Medinilla.Core.Abstractions.Sequencing;
using System.Runtime.CompilerServices;

namespace Medinilla.Core.Ocpp201.v1;

public class OcppCallSequencer(
    ICallStateStore stateStore,
    IOutboundCallQueue outboundQueue) : IOcppCallSequencer
{
    public Task<bool> TryActivateInboundAsync(string chargerId, ActiveCall call, CancellationToken ct = default)
        => stateStore.TryAcquireAsync(CallDirection.Inbound, chargerId, call, ct);

    public Task EnqueueOutboundAsync(string chargerId, OutboundCall call, CancellationToken ct = default)
        => outboundQueue.EnqueueAsync(chargerId, call, ct);

    public async Task<OutboundCall?> TryClaimNextOutboundAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        var placeholder = new ActiveCall($"claim:{Guid.NewGuid()}", connectionId);

        if (!await stateStore.TryAcquireAsync(CallDirection.Outbound, chargerId, placeholder, ct).ConfigureAwait(false))
        {
            return null;
        }

        var call = await outboundQueue.TryDequeueAsync(chargerId, ct).ConfigureAwait(false);

        if (call is null)
        {
            await ReleaseAsync(CallDirection.Outbound, chargerId, placeholder, ct).ConfigureAwait(false);
            return null;
        }

        var final = new ActiveCall(call.MessageId, connectionId);

        if (!await stateStore.TryReplaceAsync(CallDirection.Outbound, chargerId, placeholder, final, ct).ConfigureAwait(false))
        {
            // Lost the claim between the placeholder and the swap. Put the call back
            // so it is not silently dropped.
            await outboundQueue.RequeueFrontAsync(chargerId, call, ct).ConfigureAwait(false);
            return null;
        }

        return call;
    }

    public Task<ActiveCall?> GetActiveAsync(CallDirection direction, string chargerId, CancellationToken ct = default)
        => stateStore.GetAsync(direction, chargerId, ct);

    public async Task<bool> ReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default)
    {
        var cleared = await stateStore.TryReleaseAsync(direction, chargerId, expected, ct).ConfigureAwait(false);

        if (!cleared || direction != CallDirection.Outbound)
        {
            return cleared;
        }

        if (await outboundQueue.HasPendingAsync(chargerId, ct).ConfigureAwait(false))
        {
            await outboundQueue.SignalReadyAsync(chargerId, ct).ConfigureAwait(false);
        }

        return true;
    }

    public Task SignalReadyAsync(string chargerId, CancellationToken ct = default)
        => outboundQueue.SignalReadyAsync(chargerId, ct);

    public async IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ScanActiveAsync(
        CallDirection direction,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var result in stateStore.ListAsync(direction, ct).WithCancellation(ct).ConfigureAwait(false))
        {
            yield return result;
        }
    }

    public async IAsyncEnumerable<string> ScanStrandedOutboundAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chargerId in outboundQueue.ListPendingChargersAsync(ct).WithCancellation(ct).ConfigureAwait(false))
        {
            if (await stateStore.GetAsync(CallDirection.Outbound, chargerId, ct).ConfigureAwait(false) is null)
            {
                yield return chargerId;
            }
        }
    }
}
