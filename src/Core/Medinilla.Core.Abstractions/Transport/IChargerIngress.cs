namespace Medinilla.Core.Abstractions.Transport;

public interface IChargerIngress
{
    Task ConnectAsync(ChargerSession session, CancellationToken ct = default);
    Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default);
    Task DisconnectAsync(ChargerSession session, CancellationToken ct = default);
}
