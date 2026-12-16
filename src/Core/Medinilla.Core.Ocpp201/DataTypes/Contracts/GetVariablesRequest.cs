using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class GetVariablesRequest
{
    public List<GetVariableData> GetVariableData { get; set; }
}
