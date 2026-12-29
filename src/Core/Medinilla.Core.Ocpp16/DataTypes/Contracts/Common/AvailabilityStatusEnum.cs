using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

[JsonConverter(typeof(TolerantEnumConverter<AvailabilityStatusEnum>))]
public enum AvailabilityStatusEnum
{
    Unknown = 0,
    Accepted,
    Rejected,
    Scheduled,
}
