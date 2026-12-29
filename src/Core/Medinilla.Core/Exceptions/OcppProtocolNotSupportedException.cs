namespace Medinilla.Core.Exceptions;

public sealed class OcppProtocolNotSupportedException : Exception
{
    public OcppProtocolNotSupportedException(string protocol, string message)
        : base(message)
    {
        Protocol = protocol;
    }

    public string Protocol { get; }
}
