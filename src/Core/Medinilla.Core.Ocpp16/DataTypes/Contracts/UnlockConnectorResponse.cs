using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class UnlockConnectorResponse
{
    public UnlockStatusEnum Status { get; init; } = UnlockStatusEnum.Unknown;
}
