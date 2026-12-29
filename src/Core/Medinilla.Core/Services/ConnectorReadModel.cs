using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.Services;

public sealed record ConnectorReadModel(
    int? EvseId,
    int ConnectorId,
    ConnectorStatus? ConnectorStatus,
    string? ConnectorType,
    DateTime ModifiedAt,
    string? ErrorCode = null,
    string? VendorErrorCode = null,
    string? VendorId = null,
    string? Info = null);
