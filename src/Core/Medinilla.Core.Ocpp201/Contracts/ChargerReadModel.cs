using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;

namespace Medinilla.Core.Ocpp201.Contracts;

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
