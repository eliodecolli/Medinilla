using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.Events;

/// <summary>
/// Fully materialized connector status values prepared after a committed
/// StatusNotification. The timestamp is the effective value persisted by the workflow.
/// </summary>
public sealed record StatusNotificationSnapshot(
    string ChargerId,
    Guid AccountId,
    int? EvseId,
    int ConnectorId,
    ConnectorStatus ConnectorStatus,
    DateTime StatusTimestampUtc,
    string? ErrorCode = null,
    string? VendorErrorCode = null,
    string? VendorId = null,
    string? Info = null);

/// <summary>
/// Fully materialized transaction lifecycle values prepared by the transaction
/// workflow. No database or deferred-query access is allowed from mapping.
/// </summary>
public sealed record TransactionLifecycleSnapshot(
    string ChargerId,
    Guid AccountId,
    string TransactionId,
    decimal? ConsumptionWh,
    DateTime TimestampUtc,
    string? ReviewReason = null);

/// <summary>
/// Fully materialized registration inventory snapshot prepared from the charger's stored
/// connector components. The report-specific versus accumulated scope remains unresolved.
/// </summary>
public sealed record ChargerRegistrationSnapshot(
    string ChargerId,
    Guid AccountId,
    IReadOnlyList<RegisteredConnectorSnapshot> Connectors,
    DateTime TimestampUtc);

public sealed record RegisteredConnectorSnapshot(
    int EvseId,
    int ConnectorId,
    string? ConnectorType);
