using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;

namespace Medinilla.Core.Ocpp16.DataAccess.Relational.Models;

public class Ocpp16TransactionSample
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public Guid? TransactionId { get; set; }

    public int? ConnectorId { get; set; }

    public DateTime Timestamp { get; set; }

    public Measurand Measurand { get; set; }

    public MeasurementLocation Location { get; set; }

    public ReadingContext Context { get; set; }

    public MeasurementPhase? Phase { get; set; }

    public string Unit { get; set; } = "Wh";

    public decimal Value { get; set; }

    public virtual ChargingStation ChargingStation { get; set; } = null!;

    public virtual Ocpp16Transaction? Transaction { get; set; }
}
