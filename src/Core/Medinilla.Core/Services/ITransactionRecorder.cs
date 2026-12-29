using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;

namespace Medinilla.Core.Services;

public interface ITransactionRecorder
{
    Task<StartOutcome> StartAsync(TransactionStarted fact, CancellationToken cancellationToken = default);

    Task RecordSamplesAsync(SamplesReported fact, CancellationToken cancellationToken = default);

    Task<StopOutcome> StopAsync(TransactionStopped fact, CancellationToken cancellationToken = default);
}

public sealed record TransactionStarted(
    Guid ChargingStationId,
    string Protocol,
    string? WireId,
    string? StartKey,
    int? EvseId,
    int? ConnectorId,
    string? PresentedToken,
    Guid? IdTokenId,
    string? AuthorizationStatus,
    DateTime? StartedAt,
    decimal? MeterStartWh);

public sealed record SampleReading(
    DateTime Timestamp,
    Measurand Measurand,
    MeasurementLocation Location,
    ReadingContext Context,
    MeasurementPhase? Phase,
    decimal Value,
    string? Unit,
    int Multiplier);

public sealed record SamplesReported(
    Guid ChargingStationId,
    Guid? TransactionId,
    int? EvseId,
    int? ConnectorId,
    IReadOnlyCollection<SampleReading> Samples);

public sealed record TransactionStopped(
    Guid ChargingStationId,
    Guid? TransactionId,
    string? WireId,
    string? StopKey,
    string? Protocol,
    int? ConnectorId,
    DateTime? EndedAt,
    decimal? MeterStopWh,
    decimal? EnergyWh,
    TransactionStopReason? StopReason,
    string? RawStopReason,
    string? StopToken,
    Guid? IdTokenId,
    bool IdConfirmed,
    TransactionReviewReason? ReviewReason,
    bool PreserveExistingStop = false);

public sealed record StartOutcome(Transaction Transaction, bool WasNew);

public sealed record StopOutcome(Transaction Transaction, bool WasNewlyEnded);
