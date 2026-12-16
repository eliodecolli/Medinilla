namespace Medinilla.Core.Abstractions.Sequencing;

public interface IChargerTransport
{
    Task SendAsync(string chargerId, ChargerConnection to, byte[] ocppFrame, CancellationToken ct = default);
}
