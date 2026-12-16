using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargerConfig;

namespace Medinilla.Core.Ocpp201.DataAccess.Relational.Models;

public class EvseConnector
{
    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public int EvseId { get; set; }

    public int ConnectorId { get; set; }

    public string ConnectorStatus { get; set; }

    public DateTime ModifiedAt { get; set; }

    public virtual ChargingStation ChargingStation { get; set; }
    
    public virtual ICollection<ChargerComponent> Components { get; set; } = new List<ChargerComponent>();
}
