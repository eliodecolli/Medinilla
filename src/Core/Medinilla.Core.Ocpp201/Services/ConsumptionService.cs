using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.Interfaces.Services;

namespace Medinilla.Core.Ocpp201.Services;

public class ConsumptionService : IConsumptionService
{
    public Task<decimal?> TryComputeConsumption(IEnumerable<TransactionSample> samples)
    {
        // One transaction's overall outlet register readings, already normalized to Wh.
        var readings = samples
            .Where(IsConsumptionReading)
            .OrderBy(s => s.Timestamp)
            .ToList();

        return Task.FromResult(ComputeConsumption(readings));
    }

    private static bool IsConsumptionReading(TransactionSample sample) =>
        sample.Location == MeasurementLocation.Outlet &&
        sample.Measurand == Measurand.EnergyActiveImportRegister &&
        sample.Phase is null;

    private static decimal? ComputeConsumption(IReadOnlyList<TransactionSample> readings)
    {
        var begin = readings.LastOrDefault(s => s.Context == ReadingContext.TransactionBegin);
        var current = readings.LastOrDefault(s => s.Context == ReadingContext.TransactionEnd)
                      ?? readings.LastOrDefault(s => s.Context == ReadingContext.SamplePeriodic);

        if (begin is null || current is null)
        {
            return null;
        }

        // Some chargers reset their session register to zero after reporting the
        // begin reading, so a lower end value means the counter restarted rather
        // than negative consumption. The end reading is then the energy delivered.
        return current.Value < begin.Value
            ? current.Value
            : current.Value - begin.Value;
    }
}
