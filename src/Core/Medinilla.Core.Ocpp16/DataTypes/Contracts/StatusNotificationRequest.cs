using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class StatusNotificationRequest
{
    public required int ConnectorId { get; init; }

    public required ChargePointErrorCodeEnum ErrorCode { get; init; }

    public required ConnectorStatusEnum Status { get; init; }

    public DateTime? Timestamp { get; init; }

    public string? Info { get; init; }

    public string? VendorId { get; init; }

    public string? VendorErrorCode { get; init; }
}
