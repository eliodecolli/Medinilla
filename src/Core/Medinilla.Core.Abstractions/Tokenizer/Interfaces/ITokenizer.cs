namespace Medinilla.Core.Abstractions.Tokenizer.Interfaces;

public interface ITokenizer
{
    IEnumerable<IToken> Tokenize(string input);
}
