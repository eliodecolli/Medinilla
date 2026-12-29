using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.Services;

public sealed record ChargerReadModel(
    string ClientIdentifier,
    string Vendor,
    string Model,
    RegistrationStatus RegistrationStatus,
    bool Connected,
    string LatestBootNotificationReason,
    DateTime CreatedAt,
    DateTime? ModifiedAt,
    Guid AccountId,
    string? Alias,
    string? Location,
    IReadOnlyList<ConnectorReadModel> Connectors);
