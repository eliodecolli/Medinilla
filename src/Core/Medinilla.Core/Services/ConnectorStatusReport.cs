namespace Medinilla.Core.Services;

public sealed record ConnectorStatusReport(
    int? EvseId,
    int? ConnectorId,
    string Status,
    DateTime? Timestamp);
