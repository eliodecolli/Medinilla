using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MutabilityEnum
{
    ReadOnly,
    WriteOnly,
    ReadWrite
}
