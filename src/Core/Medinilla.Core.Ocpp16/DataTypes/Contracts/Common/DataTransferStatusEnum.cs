using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DataTransferStatusEnum
{
    Accepted,
    Rejected,
    UnknownMessageId,
    UnknownVendorId
}
