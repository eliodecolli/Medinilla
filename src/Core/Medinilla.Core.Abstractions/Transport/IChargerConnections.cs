namespace Medinilla.Core.Abstractions.Transport;

public interface IChargerConnections
{
    // False when no live connection matches; the frame is dropped.
    Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default);

    Task CloseAsync(string chargerId, string reason, CancellationToken ct = default);

    // Keeps connections that logged in with this key version or a later one, so a
    // message that arrives late cannot close a connection that uses a newer key.
    // The default closes every connection, for implementations that do not track key versions.
    Task CloseAsync(
        string chargerId,
        string reason,
        int? keepCredentialKeyVersion,
        CancellationToken ct = default) =>
        CloseAsync(chargerId, reason, ct);
}
