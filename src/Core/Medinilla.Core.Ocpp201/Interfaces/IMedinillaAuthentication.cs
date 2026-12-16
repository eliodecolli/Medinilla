namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IMedinillaAuthentication
{
    public Task<string?> ValidateCredentials(string base64EncodedCredentials);
}
