using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class Ocpp16SampleStore(
    MedinillaOcppDbContext context,
    ILogger<Ocpp16SampleStore> logger)
{
    public async Task RecordAsync(
        Guid chargingStationId,
        Guid? transactionId,
        int? connectorId,
        IReadOnlyCollection<Ocpp16TransactionSample> samples,
        CancellationToken cancellationToken = default)
    {
        if (samples.Count == 0)
        {
            return;
        }

        var timestamps = samples
            .Select(sample => TimestampPrecision.TruncateToMicroseconds(sample.Timestamp))
            .Distinct()
            .ToList();
        var stored = await context.Set<Ocpp16TransactionSample>()
            .Where(sample =>
                sample.ChargingStationId == chargingStationId &&
                sample.TransactionId == transactionId &&
                timestamps.Contains(sample.Timestamp))
            .ToListAsync(cancellationToken);
        var local = context.Set<Ocpp16TransactionSample>().Local
            .Where(sample =>
                sample.ChargingStationId == chargingStationId &&
                sample.TransactionId == transactionId);

        var existing = new Dictionary<SampleKey, Ocpp16TransactionSample>();
        foreach (var storedSample in stored.Concat(local))
        {
            existing.TryAdd(KeyOf(chargingStationId, storedSample), storedSample);
        }

        foreach (var sample in samples)
        {
            var (value, unit) = UnitNormalizer.Normalize(sample.Value, sample.Unit, sample.Measurand);
            var timestamp = TimestampPrecision.TruncateToMicroseconds(sample.Timestamp);
            var key = new SampleKey(
                chargingStationId,
                transactionId,
                connectorId,
                timestamp,
                sample.Measurand,
                sample.Location,
                sample.Context,
                sample.Phase);

            if (existing.TryGetValue(key, out var storedSample))
            {
                if (storedSample.Value != value)
                {
                    logger.LogWarning(
                        "Duplicate sample for station {StationId} transaction {TransactionId} at {Timestamp} " +
                        "kept value {StoredValue} {StoredUnit} and ignored {IncomingValue} {IncomingUnit}.",
                        chargingStationId,
                        transactionId,
                        timestamp,
                        storedSample.Value,
                        storedSample.Unit,
                        value,
                        unit);
                }
                continue;
            }

            sample.Id = Guid.NewGuid();
            sample.ChargingStationId = chargingStationId;
            sample.TransactionId = transactionId;
            sample.ConnectorId = connectorId;
            sample.Timestamp = timestamp;
            sample.Unit = unit;
            sample.Value = value;
            context.Set<Ocpp16TransactionSample>().Add(sample);
            existing[key] = sample;
        }
    }

    private static SampleKey KeyOf(Guid chargingStationId, Ocpp16TransactionSample sample) =>
        new(
            chargingStationId,
            sample.TransactionId,
            sample.ConnectorId,
            sample.Timestamp,
            sample.Measurand,
            sample.Location,
            sample.Context,
            sample.Phase);

    private readonly record struct SampleKey(
        Guid ChargingStationId,
        Guid? TransactionId,
        int? ConnectorId,
        DateTime Timestamp,
        Measurand Measurand,
        MeasurementLocation Location,
        ReadingContext Context,
        MeasurementPhase? Phase);
}
