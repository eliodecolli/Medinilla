namespace Medinilla.Core.Ocpp201.v1.Exceptions;

public sealed class ChargerNotConnectedException(string clientIdentifier)
    : Exception($"Charger '{clientIdentifier}' is not connected to any instance.")
{
    public string ClientIdentifier { get; } = clientIdentifier;
}
