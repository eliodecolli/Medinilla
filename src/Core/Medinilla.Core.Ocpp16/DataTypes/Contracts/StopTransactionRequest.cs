using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class StopTransactionRequest
{
    public string? IdTag { get; init; }

    public required decimal MeterStop { get; init; }

    public required DateTime Timestamp { get; init; }

    public required int TransactionId { get; init; }

    public string? Reason { get; init; }

    public List<MeterValue>? TransactionData { get; init; }
}
