using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Infrastructure.WAMP;

namespace Medinilla.Core.Interfaces;

public interface IOcppCallRouter
{
    Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default);

    Task HandleConnectAsync(string chargerId, ChargerConnection connection, CancellationToken ct = default);

    Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default);

    // Throws ChargerNotConnectedException when the charger has no location.
    Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default);

    Task DispatchReadyAsync(string chargerId, CancellationToken ct = default);
}
