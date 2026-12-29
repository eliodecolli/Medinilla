namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class StartTransactionRequest
{
    public required int ConnectorId { get; init; }

    public required string IdTag { get; init; }

    public required decimal MeterStart { get; init; }

    public int? ReservationId { get; init; }

    public required DateTime Timestamp { get; init; }
}
