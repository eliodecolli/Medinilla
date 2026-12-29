using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ChangeAvailabilityResponse
{
    public AvailabilityStatusEnum Status { get; init; } = AvailabilityStatusEnum.Unknown;
}
