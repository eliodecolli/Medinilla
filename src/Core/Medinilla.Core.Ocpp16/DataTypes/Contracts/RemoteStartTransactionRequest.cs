namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class RemoteStartTransactionRequest
{
    public int? ConnectorId { get; init; }

    public required string IdTag { get; init; }
}
