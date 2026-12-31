using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Credentials;
using Microsoft.Extensions.Logging;
using ProtoCredentialReply = Medinilla.Transport.Redis.Comms.ChargerCredentialReply;
using ProtoLookupStatus = Medinilla.Transport.Redis.Comms.CredentialLookupStatus;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisCredentialRequestHandler(
    IChargerCredentialSource source,
    IChargerCredentialCacheWriter cache,
    IMessagePublisher publisher,
    ILogger<RedisCredentialRequestHandler> logger)
{
    public async Task HandleAsync(QueuedMessageRequest request, CancellationToken ct = default)
    {
        var credentialRequest = request.CredentialRequest;
        var result = await source.GetAsync(request.ClientIdentifier, credentialRequest.Refresh, ct);

        if (result.Status == ChargerCredentialLookupStatus.Found && result.Record is { } record)
        {
            try
            {
                await cache.WriteAsync(request.ClientIdentifier, record, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not cache the credential for {ChargerId}.", request.ClientIdentifier);
            }
        }

        var reply = new QueuedMessageResponse
        {
            ClientIdentifier = request.ClientIdentifier,
            CredentialReply = new ProtoCredentialReply
            {
                RequestId = credentialRequest.RequestId,
                Status = result.Status switch
                {
                    ChargerCredentialLookupStatus.Found => ProtoLookupStatus.Found,
                    ChargerCredentialLookupStatus.Unknown => ProtoLookupStatus.Unknown,
                    ChargerCredentialLookupStatus.Unavailable => ProtoLookupStatus.Unavailable,
                    _ => ProtoLookupStatus.Unavailable,
                },
                Record = result.Status == ChargerCredentialLookupStatus.Found && result.Record is not null
                    ? result.Record.ToProto()
                    : null,
            },
        };

        await publisher.PublishAsync(request.RoutingKey, reply.ToByteArray(), ct);
    }
}
