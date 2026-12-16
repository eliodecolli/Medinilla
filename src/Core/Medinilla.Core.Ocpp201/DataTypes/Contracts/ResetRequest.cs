using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class ResetRequest
{
    public ResetEnum Type { get; set; }

    public int? EvseId { get; set; }
}
