namespace Medinilla.Core.Abstractions.Sequencing;

public interface IChargerTransport
{
    Task SendAsync(string chargerId, ChargerRoute to, byte[] ocppFrame, CancellationToken ct = default);
}
