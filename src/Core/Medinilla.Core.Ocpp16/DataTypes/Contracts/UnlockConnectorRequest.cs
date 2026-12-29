namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class UnlockConnectorRequest
{
    public required int ConnectorId { get; init; }
}
