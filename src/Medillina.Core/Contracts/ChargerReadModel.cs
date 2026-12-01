namespace Medinilla.Core.Contracts;

public sealed record ChargerReadModel(
    string ClientIdentifier,
    string Vendor,
    string Model,
    bool Booted,
    string LatestBootNotificationReason,
    DateTime CreatedAt,
    DateTime? ModifiedAt,
    Guid AccountId,
    string? Alias,
    string? Location,
    IReadOnlyList<ConnectorReadModel> Connectors);
