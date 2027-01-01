using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Enums;

namespace Medinilla.Core.Ocpp16.DataAccess.Relational.Models;

public class Ocpp16Transaction
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public int Number { get; set; }

    public string? StartKey { get; set; }

    public string? StopKey { get; set; }

    public int? ConnectorId { get; set; }

    public string? PresentedToken { get; set; }

    public string? StopToken { get; set; }

    public Guid? IdTokenId { get; set; }

    public string? AuthorizationStatus { get; set; }

    public DateTime? StartedAt { get; set; }

    public decimal? MeterStartWh { get; set; }

    public DateTime? EndedAt { get; set; }

    public decimal? MeterStopWh { get; set; }

    public decimal? EnergyWh { get; set; }

    public TransactionStopReason? StopReason { get; set; }

    public string? RawStopReason { get; set; }

    public TransactionReviewReason? ReviewReason { get; set; }

    public DateTime CreatedAt { get; set; }

    public int Version { get; set; }

    public virtual ChargingStation ChargingStation { get; set; } = null!;

    public virtual IdToken? IdToken { get; set; }

    public virtual ICollection<Ocpp16TransactionSample> Samples { get; set; } = new List<Ocpp16TransactionSample>();
}
