using System.Linq.Expressions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Services;

public sealed class TransactionRecorder(
    MedinillaOcppDbContext context,
    ILogger<TransactionRecorder> logger) : ITransactionRecorder
{
    public async Task<StartOutcome> StartAsync(TransactionStarted fact, CancellationToken cancellationToken = default)
    {
        if (fact.StartKey is not null)
        {
            var retried = await FindAsync(
                fact.ChargingStationId,
                transaction => transaction.StartKey == fact.StartKey,
                cancellationToken);
            if (retried is not null)
            {
                return new StartOutcome(retried, WasNew: false);
            }
        }

        Transaction? transaction = null;
        if (fact.WireId is not null)
        {
            transaction = await FindAsync(
                fact.ChargingStationId,
                candidate => candidate.WireId == fact.WireId,
                cancellationToken);
        }

        var wasNew = transaction is null;
        if (transaction is null)
        {
            transaction = new Transaction
            {
                Id = Guid.NewGuid(),
                ChargingStationId = fact.ChargingStationId,
                Protocol = fact.Protocol,
                WireId = fact.WireId,
                StartKey = fact.StartKey,
                CreatedAt = TimestampPrecision.TruncateToMicroseconds(DateTime.UtcNow),
                Version = 1,
            };
            ApplyStart(transaction, fact);
            context.Set<Transaction>().Add(transaction);
            return new StartOutcome(transaction, WasNew: true);
        }

        if (ApplyStart(transaction, fact))
        {
            transaction.Version++;
        }

        return new StartOutcome(transaction, wasNew);
    }

    public async Task RecordSamplesAsync(SamplesReported fact, CancellationToken cancellationToken = default)
    {
        if (fact.Samples.Count == 0)
        {
            return;
        }

        var timestamps = fact.Samples
            .Select(reading => TimestampPrecision.TruncateToMicroseconds(reading.Timestamp))
            .Distinct()
            .ToList();
        var stored = await context.Set<TransactionSample>()
            .Where(sample =>
                sample.ChargingStationId == fact.ChargingStationId &&
                sample.TransactionId == fact.TransactionId &&
                timestamps.Contains(sample.Timestamp))
            .ToListAsync(cancellationToken);
        var local = context.Set<TransactionSample>().Local
            .Where(sample =>
                sample.ChargingStationId == fact.ChargingStationId &&
                sample.TransactionId == fact.TransactionId);

        var existing = new Dictionary<SampleKey, TransactionSample>();
        foreach (var sample in stored.Concat(local))
        {
            existing.TryAdd(KeyOf(fact.ChargingStationId, sample), sample);
        }

        foreach (var reading in fact.Samples)
        {
            var (value, unit) = UnitNormalizer.Normalize(reading.Value, reading.Unit, reading.Multiplier);
            if (string.IsNullOrWhiteSpace(reading.Unit) && !IsEnergy(reading.Measurand))
            {
                unit = string.Empty;
            }
            var timestamp = TimestampPrecision.TruncateToMicroseconds(reading.Timestamp);
            var key = new SampleKey(
                fact.ChargingStationId,
                fact.TransactionId,
                fact.EvseId,
                fact.ConnectorId,
                timestamp,
                reading.Measurand,
                reading.Location,
                reading.Context,
                reading.Phase);

            if (existing.TryGetValue(key, out var storedSample))
            {
                if (storedSample.Value != value)
                {
                    logger.LogWarning(
                        "Duplicate sample for station {StationId} transaction {TransactionId} at {Timestamp} " +
                        "kept value {StoredValue} {StoredUnit} and ignored {IncomingValue} {IncomingUnit}.",
                        fact.ChargingStationId,
                        fact.TransactionId,
                        timestamp,
                        storedSample.Value,
                        storedSample.Unit,
                        value,
                        unit);
                }
                continue;
            }

            var sample = new TransactionSample
            {
                Id = Guid.NewGuid(),
                ChargingStationId = fact.ChargingStationId,
                TransactionId = fact.TransactionId,
                EvseId = fact.EvseId,
                ConnectorId = fact.ConnectorId,
                Timestamp = timestamp,
                Measurand = reading.Measurand,
                Location = reading.Location,
                Context = reading.Context,
                Phase = reading.Phase,
                Unit = unit,
                Value = value,
            };
            context.Set<TransactionSample>().Add(sample);
            existing[key] = sample;
        }
    }

    public async Task<StopOutcome> StopAsync(TransactionStopped fact, CancellationToken cancellationToken = default)
    {
        Transaction? transaction = null;
        if (fact.TransactionId.HasValue)
        {
            transaction = context.Set<Transaction>().Local
                .FirstOrDefault(t => t.Id == fact.TransactionId.Value);
            if (transaction is null)
            {
                transaction = await context.Set<Transaction>()
                    .FirstOrDefaultAsync(t => t.Id == fact.TransactionId.Value, cancellationToken);
            }
        }

        if (transaction is null && fact.WireId is not null)
        {
            transaction = await FindAsync(
                fact.ChargingStationId,
                candidate => candidate.WireId == fact.WireId,
                cancellationToken);
        }

        if (transaction is null && fact.StopKey is not null)
        {
            transaction = await FindAsync(
                fact.ChargingStationId,
                candidate => candidate.StopKey == fact.StopKey,
                cancellationToken);
        }

        if (transaction is null)
        {
            transaction = new Transaction
            {
                Id = Guid.NewGuid(),
                ChargingStationId = fact.ChargingStationId,
                Protocol = fact.Protocol ?? string.Empty,
                StopKey = fact.StopKey,
                ConnectorId = fact.ConnectorId,
                CreatedAt = TimestampPrecision.TruncateToMicroseconds(DateTime.UtcNow),
                Version = 1,
            };
            var newlyEnded = ApplyStop(transaction, fact);
            context.Set<Transaction>().Add(transaction);
            return new StopOutcome(transaction, newlyEnded);
        }

        var wasEnded = transaction.EndedAt.HasValue;
        var changed = ApplyStop(transaction, fact);
        if (changed)
        {
            transaction.Version++;
        }

        return new StopOutcome(transaction, !wasEnded && transaction.EndedAt.HasValue);
    }

    private async Task<Transaction?> FindAsync(
        Guid chargingStationId,
        Expression<Func<Transaction, bool>> predicate,
        CancellationToken cancellationToken)
    {
        var matches = predicate.Compile();
        var local = context.Set<Transaction>().Local
            .FirstOrDefault(transaction =>
                transaction.ChargingStationId == chargingStationId && matches(transaction));
        if (local is not null)
        {
            return local;
        }

        return await context.Set<Transaction>()
            .Where(transaction => transaction.ChargingStationId == chargingStationId)
            .Where(predicate)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static bool ApplyStart(Transaction transaction, TransactionStarted fact)
    {
        var changed = false;
        if (fact.EvseId.HasValue && transaction.EvseId != fact.EvseId)
        {
            transaction.EvseId = fact.EvseId;
            changed = true;
        }
        if (fact.ConnectorId.HasValue && transaction.ConnectorId != fact.ConnectorId)
        {
            transaction.ConnectorId = fact.ConnectorId;
            changed = true;
        }
        if (fact.PresentedToken is not null
            && (transaction.PresentedToken is null || fact.StartedAt.HasValue)
            && transaction.PresentedToken != fact.PresentedToken)
        {
            transaction.PresentedToken = fact.PresentedToken;
            changed = true;
        }
        if (fact.IdTokenId.HasValue
            && (transaction.IdTokenId is null || fact.StartedAt.HasValue)
            && transaction.IdTokenId != fact.IdTokenId)
        {
            transaction.IdTokenId = fact.IdTokenId;
            changed = true;
        }
        if (fact.AuthorizationStatus is not null
            && (transaction.AuthorizationStatus is null || fact.StartedAt.HasValue)
            && transaction.AuthorizationStatus != fact.AuthorizationStatus)
        {
            transaction.AuthorizationStatus = fact.AuthorizationStatus;
            changed = true;
        }
        if (fact.StartedAt.HasValue)
        {
            var startedAt = TimestampPrecision.TruncateToMicroseconds(fact.StartedAt.Value);
            if (transaction.StartedAt != startedAt)
            {
                transaction.StartedAt = startedAt;
                changed = true;
            }
        }
        if (fact.MeterStartWh.HasValue && transaction.MeterStartWh != fact.MeterStartWh)
        {
            transaction.MeterStartWh = fact.MeterStartWh;
            changed = true;
        }

        return changed;
    }

    private static bool ApplyStop(Transaction transaction, TransactionStopped fact)
    {
        var changed = false;
        var preserveEnd = fact.PreserveExistingStop && transaction.EndedAt.HasValue;
        if (!preserveEnd)
        {
            if (fact.EndedAt.HasValue)
            {
                var endedAt = TimestampPrecision.TruncateToMicroseconds(fact.EndedAt.Value);
                if (transaction.EndedAt != endedAt)
                {
                    transaction.EndedAt = endedAt;
                    changed = true;
                }
            }
            if (fact.MeterStopWh.HasValue && transaction.MeterStopWh != fact.MeterStopWh)
            {
                transaction.MeterStopWh = fact.MeterStopWh;
                changed = true;
            }
            if (fact.EnergyWh.HasValue && transaction.EnergyWh != fact.EnergyWh)
            {
                transaction.EnergyWh = fact.EnergyWh;
                changed = true;
            }
            if (fact.StopReason.HasValue && transaction.StopReason != fact.StopReason)
            {
                transaction.StopReason = fact.StopReason;
                changed = true;
            }
            if (fact.RawStopReason is not null && transaction.RawStopReason != fact.RawStopReason)
            {
                transaction.RawStopReason = fact.RawStopReason;
                changed = true;
            }
            if (fact.StopToken is not null && transaction.StopToken != fact.StopToken)
            {
                transaction.StopToken = fact.StopToken;
                changed = true;
            }
            if (fact.IdTokenId.HasValue && transaction.IdTokenId is null && transaction.IdTokenId != fact.IdTokenId)
            {
                transaction.IdTokenId = fact.IdTokenId;
                changed = true;
            }
            if (fact.IdConfirmed && !transaction.IdConfirmed)
            {
                transaction.IdConfirmed = true;
                changed = true;
            }
            if (fact.ConnectorId.HasValue && transaction.ConnectorId != fact.ConnectorId)
            {
                transaction.ConnectorId = fact.ConnectorId;
                changed = true;
            }
        }
        if (fact.ReviewReason.HasValue && transaction.ReviewReason != fact.ReviewReason)
        {
            transaction.ReviewReason = fact.ReviewReason;
            changed = true;
        }
        if (fact.StopKey is not null && transaction.StopKey != fact.StopKey)
        {
            transaction.StopKey = fact.StopKey;
            changed = true;
        }

        return changed;
    }

    // Wh is the protocols' default unit for energy only.
    private static bool IsEnergy(Measurand measurand) =>
        measurand.ToString().StartsWith("Energy", StringComparison.Ordinal);

    private static SampleKey KeyOf(Guid chargingStationId, TransactionSample sample) =>
        new(
            chargingStationId,
            sample.TransactionId,
            sample.EvseId,
            sample.ConnectorId,
            sample.Timestamp,
            sample.Measurand,
            sample.Location,
            sample.Context,
            sample.Phase);

    private readonly record struct SampleKey(
        Guid ChargingStationId,
        Guid? TransactionId,
        int? EvseId,
        int? ConnectorId,
        DateTime Timestamp,
        Measurand Measurand,
        MeasurementLocation Location,
        ReadingContext Context,
        MeasurementPhase? Phase);
}
