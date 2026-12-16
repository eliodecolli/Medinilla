using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class ResetResponse
{
    public ResetStatusEnum Status { get; set; }

    public StatusInfo StatusInfo { get; set; }
}
