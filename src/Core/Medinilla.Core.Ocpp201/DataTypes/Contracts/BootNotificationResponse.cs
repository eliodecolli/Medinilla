using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public sealed class BootNotificationResponse
{
    [JsonConstructor]
    public BootNotificationResponse(int interval, RegistrationStatusEnum status, StatusInfo? statusInfo, DateTime currentTime)
    {
        Interval = interval;
        Status = status;
        StatusInfo = statusInfo;
        CurrentTime = currentTime;
    }

    public DateTime CurrentTime { get; private set; }

    // TODO: This is related to the heartbeat interval and some other stuff so you gotta revisit it.
    public int Interval { get; private set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RegistrationStatusEnum Status { get; private set; }

    public StatusInfo? StatusInfo { get; private set; }
}
