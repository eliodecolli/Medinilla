using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AuthorizeStatusEnum
{
    Accepted,
    Blocked,
    Expired,
    Invalid,
    ConcurrentTx,
}
