using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class SetVariablesRequest
{
    public List<SetVariableData> SetVariableData { get; set; }
}
