namespace Medinilla.Core.Abstractions.Exceptions;

public sealed class InvalidOcppPayloadException : Exception
{
    public InvalidOcppPayloadException(Type payloadType)
        : base($"Couldn't deserialize payload to type {payloadType.Name}.")
    {
    }

    public InvalidOcppPayloadException(Type payloadType, Exception innerException)
        : base($"Couldn't deserialize payload to type {payloadType.Name}.", innerException)
    {
    }
}
