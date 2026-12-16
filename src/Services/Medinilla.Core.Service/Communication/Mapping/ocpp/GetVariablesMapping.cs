using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Service.Communication.Mapping;

public partial class MedinillaMapping
{
    public static GetVariablesRequest MapGetVariables(Medinilla.Adapters.Grpc.Contracts.Service.GetVariablesRequest request)
    {
        return new GetVariablesRequest
        {
            GetVariableData = request.GetVariableData?
                .Where(d => d is not null)
                .Select(d => new GetVariableData
                {
                    Component = new Component
                    {
                        Name = d.ComponentName ?? string.Empty,
                        Instance = string.IsNullOrEmpty(d.ComponentInstance) ? null : d.ComponentInstance,
                    },
                    Variable = new Variable
                    {
                        Name = d.VariableName ?? string.Empty,
                        Instance = string.IsNullOrEmpty(d.VariableInstance) ? null : d.VariableInstance,
                    },
                    AttributeType = Enum.TryParse<AttributeEnum>(d.AttributeType, out var attr) ? attr : null,
                })
                .ToList() ?? [],
        };
    }
}
