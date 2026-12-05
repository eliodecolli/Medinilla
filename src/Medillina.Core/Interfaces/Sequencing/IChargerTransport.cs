namespace Medinilla.Core.Interfaces.Sequencing;

public interface IChargerTransport
{
    // Null when the charger is not connected anywhere.
    Task<ChargerConnection?> LocateAsync(string chargerId, CancellationToken ct = default);

    Task SendAsync(string chargerId, ChargerConnection to, byte[] ocppFrame, CancellationToken ct = default);
}
