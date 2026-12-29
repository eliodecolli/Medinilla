namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class HeartbeatResponse
{
    public required DateTime CurrentTime { get; init; }
}
