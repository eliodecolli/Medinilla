namespace Medinilla.Core.Services;

public sealed record ConnectorReadModel(
    int EvseId,
    int ConnectorId,
    string ConnectorStatus,
    string? ConnectorType,
    DateTime ModifiedAt);
