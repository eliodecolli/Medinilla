namespace Medinilla.Core.Exceptions;

public sealed class DuplicateIdentityException(string identity, Exception? innerException = null)
    : Exception($"Identity already exists: {identity}", innerException)
{
    public string Identity { get; } = identity;
}
