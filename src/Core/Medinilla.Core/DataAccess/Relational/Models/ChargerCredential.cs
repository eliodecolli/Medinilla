namespace Medinilla.Core.DataAccess.Relational.Models;

public class ChargerCredential
{
    public Guid ChargingStationId { get; set; }

    public int Version { get; set; }

    public bool Revoked { get; set; }

    public byte[] Salt { get; set; } = [];

    public byte[] Hash { get; set; } = [];

    public int Iterations { get; set; }

    public virtual ChargingStation ChargingStation { get; set; }
}
