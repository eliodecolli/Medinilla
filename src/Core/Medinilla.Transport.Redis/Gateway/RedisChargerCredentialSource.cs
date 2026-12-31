using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Credentials;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class RedisChargerCredentialSource(
    IChargerCredentialCacheReader cache,
    IMessagePublisher publisher,
    IInstanceIdentifier instance,
    CredentialRequestTracker tracker,
    RedisTransportOptions options,
    TimeProvider timeProvider,
    ILogger<RedisChargerCredentialSource> logger) : IChargerCredentialSource
{
    public async Task<ChargerCredentialLookupResult> GetAsync(
        string chargerId,
        bool refresh,
        CancellationToken ct = default)
    {
        if (!refresh)
        {
            try
            {
                var cached = await cache.GetAsync(chargerId, ct);
                if (cached is not null)
                {
                    return ChargerCredentialLookupResult.Found(cached);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read the cached credential for {ChargerId}.", chargerId);
                return ChargerCredentialLookupResult.Unavailable;
            }
        }

        if (tracker.Acquire(chargerId) is not { } request)
        {
            logger.LogWarning("Too many credential requests are waiting for Core; refusing {ChargerId}.", chargerId);
            return ChargerCredentialLookupResult.Unavailable;
        }

        var (pending, created) = request;
        try
        {
            if (created)
            {
                // Not tied to this caller: other connections may be waiting for the same reply.
                _ = TimeoutAsync(pending);
                _ = PublishAsync(pending, refresh);
            }

            return await pending.Completion.Task.WaitAsync(ct);
        }
        finally
        {
            tracker.Release(pending);
        }
    }

    private async Task PublishAsync(PendingCredentialRequest pending, bool refresh)
    {
        try
        {
            var envelope = new QueuedMessageRequest
            {
                ClientIdentifier = pending.ChargerId,
                RoutingKey = instance.RoutingKey,
                CredentialRequest = new ChargerCredentialRequest
                {
                    RequestId = pending.RequestId,
                    Refresh = refresh,
                },
            };

            await publisher.PublishAsync(options.WorkQueue, envelope.ToByteArray(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not request the credential for {ChargerId} from Core.", pending.ChargerId);
            tracker.Fail(pending, ChargerCredentialLookupResult.Unavailable);
        }
    }

    private async Task TimeoutAsync(PendingCredentialRequest pending)
    {
        try
        {
            await Task.Delay(options.CredentialRequestTimeout, timeProvider, pending.TimeoutCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        tracker.Timeout(pending);
    }
}
