namespace Medinilla.Core.Services;

public sealed record ChargerStartRequest(
    string ClientIdentifier,
    int? EvseId,
    int? ConnectorId,
    int RemoteStartId,
    IssuedToken Token,
    string MessageId);

public sealed record ChargerStopRequest(
    string ClientIdentifier,
    string TransactionId,
    string MessageId);

public sealed record ChargerResetRequest(
    string ClientIdentifier,
    ChargerResetMode Mode,
    int? EvseId,
    string MessageId);

public sealed record ChargerStartCommand(
    string ClientIdentifier,
    int? EvseId,
    int? ConnectorId,
    int RemoteStartId,
    Guid AuthorizationUserId,
    long DurationSeconds,
    string MessageId);

public sealed record ChargerStartResult(IssuedToken Token, string CorrelationId);
