using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Abstractions.Interfaces;

public interface IOcppMessageParser
{
    void LoadRaw(string input);

    OcppCallResult ParseResult();

    OcppCallError ParseError();

    OcppCallRequest ParseCall();

    OcppJMessageType GetMessageType();

    string? TryExtractMessageId();
}
