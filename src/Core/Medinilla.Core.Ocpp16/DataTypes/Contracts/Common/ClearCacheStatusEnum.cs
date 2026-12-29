using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

[JsonConverter(typeof(TolerantEnumConverter<ClearCacheStatusEnum>))]
public enum ClearCacheStatusEnum
{
    Unknown = 0,
    Accepted,
    Rejected,
}
