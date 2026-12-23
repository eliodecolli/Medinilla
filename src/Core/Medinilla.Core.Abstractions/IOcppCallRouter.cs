using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Abstractions;

public interface IOcppCallRouter
{
    Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default);

    Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default);

    // Throws ChargerNotConnectedException when the charger has no route.
    Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default);
}
