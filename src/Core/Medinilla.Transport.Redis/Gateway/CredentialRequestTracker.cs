using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Credentials;
using ProtoLookupStatus = Medinilla.Transport.Redis.Comms.CredentialLookupStatus;

namespace Medinilla.Transport.Redis.Gateway;

public sealed class CredentialRequestTracker
{
    // Strangers can open connections with any identity, and Core shares this queue with charger traffic.
    internal const int MaxPending = 1000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, PendingCredentialRequest> _byCharger = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingCredentialRequest> _byRequestId = new(StringComparer.Ordinal);

    internal (PendingCredentialRequest Pending, bool Created)? Acquire(string chargerId)
    {
        lock (_lock)
        {
            if (_byCharger.TryGetValue(chargerId, out var existing))
            {
                existing.Waiters++;
                return (existing, false);
            }

            if (_byCharger.Count >= MaxPending)
            {
                return null;
            }

            var pending = new PendingCredentialRequest(Guid.NewGuid().ToString("N"), chargerId)
            {
                Waiters = 1,
            };
            _byCharger[chargerId] = pending;
            _byRequestId[pending.RequestId] = pending;
            return (pending, true);
        }
    }

    internal bool Complete(ChargerCredentialReply reply)
    {
        PendingCredentialRequest? pending;
        lock (_lock)
        {
            if (!_byRequestId.TryGetValue(reply.RequestId, out pending))
            {
                return false;
            }

            RemoveLocked(pending);
        }

        pending.Completion.TrySetResult(ToResult(reply));
        pending.CancelTimeout();
        return true;
    }

    internal void Timeout(PendingCredentialRequest pending)
    {
        var removed = false;
        lock (_lock)
        {
            if (_byRequestId.TryGetValue(pending.RequestId, out var current)
                && ReferenceEquals(current, pending))
            {
                RemoveLocked(pending);
                removed = true;
            }
        }

        if (removed)
        {
            pending.Completion.TrySetResult(ChargerCredentialLookupResult.Unavailable);
            pending.CancelTimeout();
        }
    }

    internal void Fail(PendingCredentialRequest pending, ChargerCredentialLookupResult result)
    {
        lock (_lock)
        {
            RemoveLocked(pending);
        }

        pending.Completion.TrySetResult(result);
        pending.CancelTimeout();
    }

    internal void Release(PendingCredentialRequest pending)
    {
        bool release;
        lock (_lock)
        {
            if (pending.Waiters > 0)
            {
                pending.Waiters--;
            }

            release = pending.Waiters == 0;
            if (release)
            {
                RemoveLocked(pending);
            }
        }

        if (release)
        {
            pending.CancelTimeout();
        }
    }

    private void RemoveLocked(PendingCredentialRequest pending)
    {
        if (_byRequestId.TryGetValue(pending.RequestId, out var byId) && ReferenceEquals(byId, pending))
        {
            _byRequestId.Remove(pending.RequestId);
        }

        if (_byCharger.TryGetValue(pending.ChargerId, out var byCharger) && ReferenceEquals(byCharger, pending))
        {
            _byCharger.Remove(pending.ChargerId);
        }
    }

    private static ChargerCredentialLookupResult ToResult(ChargerCredentialReply reply) =>
        reply.Status switch
        {
            ProtoLookupStatus.Found when reply.Record is not null =>
                ChargerCredentialLookupResult.Found(reply.Record.ToDomain()),
            ProtoLookupStatus.Unknown => ChargerCredentialLookupResult.Unknown,
            _ => ChargerCredentialLookupResult.Unavailable,
        };
}

internal sealed class PendingCredentialRequest(string requestId, string chargerId)
{
    public string RequestId { get; } = requestId;
    public string ChargerId { get; } = chargerId;
    public TaskCompletionSource<ChargerCredentialLookupResult> Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    public CancellationTokenSource TimeoutCancellation { get; } = new();
    public int Waiters { get; set; }

    public void CancelTimeout()
    {
        try
        {
            TimeoutCancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
