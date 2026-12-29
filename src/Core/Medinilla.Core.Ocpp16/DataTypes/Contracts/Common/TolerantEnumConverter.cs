using System.Text.Json;
using System.Text.Json.Serialization;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

public sealed class TolerantEnumConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return default;
        }

        var value = reader.GetString()?.Trim();
        return Enum.GetValues<TEnum>().FirstOrDefault(candidate =>
            string.Equals(candidate.ToString(), value, StringComparison.OrdinalIgnoreCase));
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }
}
