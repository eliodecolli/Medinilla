using Medinilla.Core.Abstractions;

namespace Medinilla.Gateway;

public sealed class GatewayOptions
{
    // Subprotocols this gateway accepts, in preference order. The first is the fallback.
    public List<string> Protocols { get; set; } = [OcppProtocols.Ocpp201];
}
