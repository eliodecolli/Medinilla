using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AttributeEnum
{
    Actual,
    Target,
    MinSet,
    MaxSet
}
