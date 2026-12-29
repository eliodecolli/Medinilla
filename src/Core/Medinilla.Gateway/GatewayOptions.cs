using Medinilla.Core.Abstractions;

namespace Medinilla.Gateway;

public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    // Subprotocols this gateway accepts, in preference order.
    public List<string> Protocols { get; set; } = [OcppProtocols.Ocpp201, OcppProtocols.Ocpp16];

    public bool AllowAnonymous { get; set; }

    public bool AllowInsecureTransport { get; set; }

    public List<string> TrustedProxies { get; set; } = [];
}
