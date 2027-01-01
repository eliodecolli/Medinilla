using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class Ocpp16SampleStore(
    MedinillaOcppDbContext context,
    ILogger<Ocpp16SampleStore> logger)
{
    public async Task RecordAsync(
        Guid stationId,
        Guid? transactionId,
        IReadOnlyCollection<Ocpp16TransactionSample> samples)
    {
        if (samples.Count == 0)
        {
            return;
        }

        var times = samples.Select(sample => sample.Timestamp).Distinct().ToList();
        var known = await context.Set<Ocpp16TransactionSample>()
            .Where(sample =>
                sample.ChargingStationId == stationId &&
                sample.TransactionId == transactionId &&
                times.Contains(sample.Timestamp))
            .ToDictionaryAsync(KeyOf);

        foreach (var sample in samples)
        {
            var key = KeyOf(sample);
            if (known.TryAdd(key, sample))
            {
                context.Set<Ocpp16TransactionSample>().Add(sample);
            }
            else if (known[key].Value != sample.Value)
            {
                logger.LogWarning(
                    "Repeated reading for station {StationId} transaction {TransactionId} at {Timestamp} " +
                    "has a different value: kept {StoredValue}, ignored {IncomingValue}.",
                    stationId,
                    transactionId,
                    sample.Timestamp,
                    known[key].Value,
                    sample.Value);
            }
        }
    }

    private static (int?, DateTime, Measurand, MeasurementLocation, ReadingContext, MeasurementPhase?) KeyOf(
        Ocpp16TransactionSample sample) =>
        (sample.ConnectorId, sample.Timestamp, sample.Measurand, sample.Location, sample.Context, sample.Phase);
}
