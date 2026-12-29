namespace Medinilla.Core.DataAccess.Relational.Models;

public class ChargerCredential
{
    public Guid ChargingStationId { get; set; }

    public int Version { get; set; }

    public int KeyVersion { get; set; }

    public bool Revoked { get; set; }

    public byte[] Salt { get; set; } = [];

    public byte[] Hash { get; set; } = [];

    public int Iterations { get; set; }

    public int? PendingKeyVersion { get; set; }

    public byte[]? PendingSalt { get; set; }

    public byte[]? PendingHash { get; set; }

    public int? PendingIterations { get; set; }

    public string? PendingMessageId { get; set; }

    public virtual ChargingStation ChargingStation { get; set; }
}
