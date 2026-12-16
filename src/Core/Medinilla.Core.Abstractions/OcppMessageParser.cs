using Medinilla.Core.Abstractions.Interfaces;
using Medinilla.Core.Abstractions.Tokenizer;
using Medinilla.Core.Abstractions.Tokenizer.Interfaces;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Abstractions;

public sealed class OcppMessageParser : IOcppMessageParser
{
    private readonly ITokenizer _tokenizer;
    private List<IToken> _tokens;

    public OcppMessageParser()
    {
        _tokenizer = new OcppMessageTokenizer();
        _tokens = new List<IToken>();
    }

    public void LoadRaw(string input)
    {
       _tokens = _tokenizer.Tokenize(input).ToList();
    }

    private void AssertLoadFirst()
    {
        if (_tokens.Count == 0)
        {
            throw new Exception("Invalid Operation: Load the input first before using the parser.");
        }
    }

    public string? TryExtractMessageId()
    {
        AssertLoadFirst();

        return _tokens[1].Value;
    }

    public OcppJMessageType GetMessageType()
    {
        AssertLoadFirst();

        if (_tokens[0].Type == TokenType.Integer)
        {
            return (OcppJMessageType)int.Parse(_tokens[0].Value);
        }

        return default;
    }

    public OcppCallRequest ParseCall()
    {
        AssertLoadFirst();

        return new OcppCallRequest(_tokens[1].Value, _tokens[2].Value, _tokens[3].Value);
    }

    public OcppCallError ParseError()
    {
        AssertLoadFirst();

        return new OcppCallError(_tokens[1].Value, _tokens[2].Value, _tokens[3].Value, _tokens[4].Value);
    }

    public OcppCallResult ParseResult()
    {
        AssertLoadFirst();

        return new OcppCallResult(_tokens[1].Value, _tokens[2].Value);
    }
}
