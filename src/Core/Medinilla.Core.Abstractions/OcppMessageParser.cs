using System.Text;
using System.Text.Json;
using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.Interfaces;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Abstractions;

public sealed class OcppMessageParser : IOcppMessageParser
{
    private string? _raw;
    private JsonElement? _root;

    public void LoadRaw(string input)
    {
        _raw = input;
        _root = null;

        using var document = JsonDocument.Parse(input);
        _root = document.RootElement.Clone();
    }

    public string? TryExtractMessageId()
    {
        if (_root is { } root)
        {
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2)
            {
                return null;
            }

            var idElement = root[1];
            return idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
        }

        return TryReadHeaderFromRaw(out _, out var messageId) ? messageId : null;
    }

    public OcppJMessageType GetMessageType()
    {
        if (_root is { } root)
        {
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            {
                throw new InvalidOcppCallException("MessageType");
            }

            var typeElement = root[0];
            if (typeElement.ValueKind == JsonValueKind.Number && typeElement.TryGetInt32(out var type))
            {
                return (OcppJMessageType)type;
            }

            return default;
        }

        if (TryReadHeaderFromRaw(out var messageType, out _))
        {
            return messageType;
        }

        throw new InvalidOcppCallException("MessageType");
    }

    public OcppCallRequest ParseCall()
    {
        var root = RequireRoot();

        return new OcppCallRequest(
            ReadString(ElementAt(root, 1), "MessageId"),
            ReadString(ElementAt(root, 2), "Action"),
            ElementAt(root, 3).GetRawText());
    }

    public OcppCallError ParseError()
    {
        var root = RequireRoot();

        return new OcppCallError(
            ReadString(ElementAt(root, 1), "MessageId"),
            ReadString(ElementAt(root, 2), "ErrorCode"),
            ReadString(ElementAt(root, 3), "ErrorDescription"),
            ElementAt(root, 4).GetRawText());
    }

    public OcppCallResult ParseResult()
    {
        var root = RequireRoot();

        return new OcppCallResult(
            ReadString(ElementAt(root, 1), "MessageId"),
            ElementAt(root, 2).GetRawText());
    }

    private JsonElement RequireRoot()
    {
        if (_root is not { } root)
        {
            throw new InvalidOperationException("Load the raw message before parsing.");
        }

        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOcppCallException("Message");
        }

        return root;
    }

    private static JsonElement ElementAt(JsonElement root, int index)
    {
        if (root.GetArrayLength() <= index)
        {
            throw new InvalidOcppCallException($"element {index}");
        }

        return root[index];
    }

    private static string ReadString(JsonElement element, string fieldName)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOcppCallException(fieldName);
        }

        return element.GetString()!;
    }

    private bool TryReadHeaderFromRaw(out OcppJMessageType messageType, out string? messageId)
    {
        messageType = default;
        messageId = null;

        if (_raw is null)
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(_raw));
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return false;
            }

            if (!reader.Read())
            {
                return false;
            }

            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var typeValue))
            {
                return false;
            }

            messageType = (OcppJMessageType)typeValue;

            if (reader.Read() && reader.TokenType == JsonTokenType.String)
            {
                messageId = reader.GetString();
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
