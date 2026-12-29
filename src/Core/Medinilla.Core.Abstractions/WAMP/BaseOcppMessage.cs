using System.Text.Json;

namespace Medinilla.Core.Abstractions.WAMP;

public abstract class BaseOcppMessage
{
    public OcppJMessageType MessageType { get; protected set; }

    public string MessageId { get; protected set; }

    protected byte[] WriteFrame(Action<Utf8JsonWriter> writeRemaining)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            writer.WriteNumberValue((int)MessageType);
            writer.WriteStringValue(MessageId);
            writeRemaining(writer);
            writer.WriteEndArray();
        }

        return stream.ToArray();
    }

    protected static string NormalizeJson(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() == "null" ? "{}" : value;
}
