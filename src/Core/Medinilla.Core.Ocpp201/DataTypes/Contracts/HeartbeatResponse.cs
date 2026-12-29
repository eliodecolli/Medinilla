namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public sealed class HeartbeatResponse
{
    public HeartbeatResponse(DateTime currentTime)
    {
        CurrentTime = currentTime;
    }

    public DateTime CurrentTime { get; private set; }
}
