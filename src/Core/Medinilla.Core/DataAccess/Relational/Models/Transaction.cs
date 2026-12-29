using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;

namespace Medinilla.Core.DataAccess.Relational.Models;

public class Transaction
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public string Protocol { get; set; } = string.Empty;

    public int Number { get; set; }

    public string? WireId { get; set; }

    public string? StartKey { get; set; }

    public string? StopKey { get; set; }

    public int? EvseId { get; set; }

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

    public bool IdConfirmed { get; set; }

    public DateTime CreatedAt { get; set; }

    public int Version { get; set; }

    public virtual ChargingStation ChargingStation { get; set; } = null!;

    public virtual IdToken? IdToken { get; set; }

    public virtual ICollection<TransactionSample> Samples { get; set; } = new List<TransactionSample>();
}
