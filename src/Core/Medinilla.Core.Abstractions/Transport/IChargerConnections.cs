namespace Medinilla.Core.Abstractions.Transport;

public interface IChargerConnections
{
    // False when no live connection matches; the frame is dropped.
    Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default);

    Task CloseAsync(string chargerId, string reason, CancellationToken ct = default);
}
