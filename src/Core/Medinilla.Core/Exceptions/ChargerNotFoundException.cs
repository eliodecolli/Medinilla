namespace Medinilla.Core.Exceptions;

public sealed class ChargerNotFoundException(string clientIdentifier, Exception? innerException = null)
    : Exception($"Charger not found: {clientIdentifier}", innerException)
{
    public string ClientIdentifier { get; } = clientIdentifier;
}
