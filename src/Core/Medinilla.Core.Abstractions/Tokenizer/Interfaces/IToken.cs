namespace Medinilla.Core.Abstractions.Tokenizer.Interfaces;

public interface IToken
{
    TokenType Type { get; }

    string Value { get; }
}
