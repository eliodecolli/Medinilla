namespace Medinilla.Transport.Redis.Credentials;

internal interface ICredentialDisconnectBroadcaster
{
    Task PublishAsync(string chargerId, bool revoked, CancellationToken ct = default);
}
