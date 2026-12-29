using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

[JsonConverter(typeof(TolerantEnumConverter<UnlockStatusEnum>))]
public enum UnlockStatusEnum
{
    Unknown = 0,
    Unlocked,
    UnlockFailed,
    NotSupported,
}
