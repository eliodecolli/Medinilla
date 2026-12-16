namespace Medinilla.Core.Ocpp201.v1.Exceptions;

public sealed class ChargerNotFoundException(string clientIdentifier, Exception? innerException = null)
    : Exception($"Charger not found: {clientIdentifier}", innerException)
{
    public string ClientIdentifier { get; } = clientIdentifier;
}
