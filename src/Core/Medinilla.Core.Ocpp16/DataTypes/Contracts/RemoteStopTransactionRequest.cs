namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class RemoteStopTransactionRequest
{
    public required int TransactionId { get; init; }
}
