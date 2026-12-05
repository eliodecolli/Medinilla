namespace Medinilla.Core.Interfaces;

[Obsolete("Use IChargerTransport.")]
public interface IOcppRequestDispatcher
{
    Task SubmitRequest(string clientIdentifier, byte[] payload);
}
