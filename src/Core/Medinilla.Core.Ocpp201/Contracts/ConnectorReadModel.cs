namespace Medinilla.Core.Ocpp201.Contracts;

public sealed record ConnectorReadModel(
    int EvseId,
    int ConnectorId,
    string ConnectorStatus,
    string? ConnectorType,
    DateTime ModifiedAt);
