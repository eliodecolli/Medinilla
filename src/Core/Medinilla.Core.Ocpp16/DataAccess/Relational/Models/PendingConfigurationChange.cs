using Medinilla.Core.DataAccess.Relational.Models;

namespace Medinilla.Core.Ocpp16.DataAccess.Relational.Models;

public class PendingConfigurationChange
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public required string MessageId { get; set; }

    public required string Key { get; set; }

    public required string Value { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual ChargingStation ChargingStation { get; set; } = null!;
}
