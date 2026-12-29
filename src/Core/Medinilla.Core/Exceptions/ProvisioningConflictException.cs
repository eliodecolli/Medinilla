namespace Medinilla.Core.Exceptions;

public sealed class ProvisioningConflictException(string message, Exception? innerException = null)
    : Exception(message, innerException);
