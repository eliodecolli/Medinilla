using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ResetRequest
{
    public required ResetTypeEnum Type { get; init; }
}
