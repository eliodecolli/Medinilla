using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

public sealed class ConfigurationKey
{
    public string? Key { get; init; }

    [JsonPropertyName("readonly")]
    public bool ReadOnly { get; init; }

    public string? Value { get; init; }
}
