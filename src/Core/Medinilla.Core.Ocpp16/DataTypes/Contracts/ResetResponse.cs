using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ResetResponse
{
    public required ResetStatusEnum Status { get; init; }
}
