using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class BootNotificationResponse
{
    public required RegistrationStatusEnum Status { get; init; }

    public required DateTime CurrentTime { get; init; }

    public required int Interval { get; init; }
}
