namespace Medinilla.Core.Authorization;

public sealed class OcppAuthorizationException(string message) : Exception(message)
{
}
