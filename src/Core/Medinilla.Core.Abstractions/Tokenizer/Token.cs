using Medinilla.Core.Abstractions.Tokenizer.Interfaces;

namespace Medinilla.Core.Abstractions.Tokenizer;

public sealed class Token : IToken
{
    private readonly TokenType type;
    private readonly string value;

    public TokenType Type => type;

    public string Value => value;

    public Token(TokenType type, string value)
    {
        this.type = type;
        this.value = value;
    }
}
