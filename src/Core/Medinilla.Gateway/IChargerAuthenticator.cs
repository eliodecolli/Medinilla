using Microsoft.AspNetCore.Http;

namespace Medinilla.Gateway;

public interface IChargerAuthenticator
{
    // Runs before the WebSocket upgrade. False rejects the connection.
    Task<bool> AuthenticateAsync(string chargerId, HttpContext context, CancellationToken ct = default);
}

internal sealed class AllowAllChargerAuthenticator : IChargerAuthenticator
{
    public Task<bool> AuthenticateAsync(string chargerId, HttpContext context, CancellationToken ct = default)
        => Task.FromResult(true);
}
