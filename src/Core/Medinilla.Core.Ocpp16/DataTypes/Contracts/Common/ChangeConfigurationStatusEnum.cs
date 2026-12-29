using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

[JsonConverter(typeof(TolerantEnumConverter<ChangeConfigurationStatusEnum>))]
public enum ChangeConfigurationStatusEnum
{
    Unknown = 0,
    Accepted,
    Rejected,
    RebootRequired,
    NotSupported,
}
