using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.DataAccess.Relational.Models;

public class EvseConnector
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public int? EvseId { get; set; }

    public int ConnectorId { get; set; }

    public ConnectorStatus? ConnectorStatus { get; set; }

    public string? ConnectorType { get; set; }

    public string? ErrorCode { get; set; }

    public string? VendorErrorCode { get; set; }

    public string? VendorId { get; set; }

    public string? Info { get; set; }

    public DateTime ModifiedAt { get; set; }

    public virtual ChargingStation ChargingStation { get; set; }
}
