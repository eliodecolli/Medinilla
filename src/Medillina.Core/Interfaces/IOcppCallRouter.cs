using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Infrastructure.WAMP;

namespace Medinilla.Core.Interfaces;

public interface IOcppCallRouter
{
    [Obsolete("Use HandleFrameAsync.")]
    Task<RpcResult?> RouteOcppCall(byte[] buffer, string? clientIdentifier);

    [Obsolete("Use SubmitCallAsync.")]
    Task SubmitAsync(string clientIdentifier, OcppCallRequest request);

    [Obsolete("Use HandleDisconnectAsync.")]
    Task DisconnectClient(string clientIdentifier);

    Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default);

    Task HandleConnectAsync(string chargerId, string connectionId, CancellationToken ct = default);

    Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default);

    // Throws ChargerNotConnectedException when the charger has no route.
    Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default);

    Task DispatchReadyAsync(string chargerId, CancellationToken ct = default);
}
