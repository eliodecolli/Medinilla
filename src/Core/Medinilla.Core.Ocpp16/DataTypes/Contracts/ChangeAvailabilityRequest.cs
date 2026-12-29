using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ChangeAvailabilityRequest
{
    public required int ConnectorId { get; init; }

    public required AvailabilityTypeEnum Type { get; init; }
}
