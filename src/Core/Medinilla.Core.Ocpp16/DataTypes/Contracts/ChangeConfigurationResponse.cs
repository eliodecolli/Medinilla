using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ChangeConfigurationResponse
{
    public ChangeConfigurationStatusEnum Status { get; init; } = ChangeConfigurationStatusEnum.Unknown;
}
