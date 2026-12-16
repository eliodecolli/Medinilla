using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class SetVariablesResponse
{
    public List<SetVariableResult> SetVariableResult { get; set; }
}
