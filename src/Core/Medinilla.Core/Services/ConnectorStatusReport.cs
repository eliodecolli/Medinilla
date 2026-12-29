using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.Services;

public sealed record ConnectorStatusReport(
    int? EvseId,
    int ConnectorId,
    ConnectorStatus Status,
    DateTime? Timestamp,
    string? ErrorCode = null,
    string? VendorErrorCode = null,
    string? VendorId = null,
    string? Info = null);
