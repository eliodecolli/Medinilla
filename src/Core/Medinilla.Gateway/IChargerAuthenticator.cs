using Microsoft.AspNetCore.Http;

namespace Medinilla.Gateway;

public interface IChargerAuthenticator
{
    // Runs before the WebSocket upgrade. Allowed lets the connection proceed.
    Task<ChargerAuthenticationResult> AuthenticateAsync(string chargerId, HttpContext context, CancellationToken ct = default);
}

public sealed class AllowAllChargerAuthenticator : IChargerAuthenticator
{
    public Task<ChargerAuthenticationResult> AuthenticateAsync(string chargerId, HttpContext context, CancellationToken ct = default)
        => Task.FromResult(ChargerAuthenticationResult.Allow(null));
}
