using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GenericDeviceModelStatusEnum
{
    Accepted,
    Rejected,
    NotSupported,
    EmptyResultSet
}
