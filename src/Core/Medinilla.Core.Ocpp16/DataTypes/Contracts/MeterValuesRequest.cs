using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class MeterValuesRequest
{
    public required int ConnectorId { get; init; }

    public int? TransactionId { get; init; }

    public required List<MeterValue> MeterValue { get; init; }
}
