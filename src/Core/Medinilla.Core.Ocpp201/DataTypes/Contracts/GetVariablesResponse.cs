using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class GetVariablesResponse
{
    public List<GetVariableResult> GetVariableResult { get; set; }
}
