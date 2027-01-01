using Medinilla.Core.DataAccess.Relational.Models;

namespace Medinilla.Core.Ocpp201.DataAccess.Relational.Models;

public class TransactionSnapshot
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public required string TransactionId { get; set; }

    public decimal? Consumption { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public int Version { get; set; }

    public virtual ChargingStation ChargingStation { get; set; } = null!;
}
