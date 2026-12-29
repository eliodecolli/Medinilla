using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.Configuration;

namespace Medinilla.Core.Ocpp16.DataAccess.Relational.Models;

public class StoredConfigurationKey
{
    private string _key = string.Empty;

    public Guid Id { get; set; }

    public Guid ChargingStationId { get; set; }

    public string Key
    {
        get => _key;
        set
        {
            _key = value;
            NormalizedKey = ConfigurationKeyNames.NormalizeKey(value);
        }
    }

    public string NormalizedKey { get; private set; } = string.Empty;

    public string? Value { get; set; }

    public bool ReadOnly { get; set; }

    public bool RebootRequired { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual ChargingStation ChargingStation { get; set; } = null!;
}
