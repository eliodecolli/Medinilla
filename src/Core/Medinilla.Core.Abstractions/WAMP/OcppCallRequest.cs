using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Medinilla.Core.Abstractions.Exceptions;

namespace Medinilla.Core.Abstractions.WAMP;

public sealed class OcppCallRequest : BaseOcppMessage
{
    public OcppCallRequest(string msgId, string action, string payload)
    {
        MessageType = OcppJMessageType.CALL;
        MessageId = msgId;
        Action = action;
        Payload = payload;
    }

    public string Action { get; private set; }

    public string Payload { get; private set; }

    public T As<T>() where T : class
    {
        T? result;
        try
        {
            result = JsonSerializer.Deserialize<T>(Payload, new JsonSerializerOptions()
            {
                PropertyNameCaseInsensitive = true,
                Converters = { new DottedEnumJsonConverter() }
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidOcppPayloadException(typeof(T), ex);
        }

        if (result is not null)
        {
            return result;
        }

        throw new InvalidOcppPayloadException(typeof(T));
    }

    public OcppCallResult CreateResult<T>(T payload)
        where T : class
    {
        return new OcppCallResult(MessageId, OcppPayloadSerializer.SerializePayload(payload));
    }

    public string Serialize()
    {
        var payload = NormalizeJson(Payload);

        return Encoding.UTF8.GetString(WriteFrame(writer =>
        {
            writer.WriteStringValue(Action);
            writer.WriteRawValue(payload);
        }));
    }

    public OcppCallError CreateErrorResult<T>(string errorCode, string errorDescription = "", T? details = null)
        where T : class
    {
        return new OcppCallError(MessageId, errorCode, errorDescription, JsonSerializer.Serialize(details));
    }
}
