using System.Globalization;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging;
using AccountSettings = Medinilla.Core.DataAccess.Relational.Models.AccountSettings;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class Ocpp16MeterValueMapper(ILogger<Ocpp16MeterValueMapper> logger)
{
    // Leaves room for the conversion from kilo units.
    private const decimal MaxReading = 1_000_000_000_000_000_000m;

    public List<Ocpp16TransactionSample> MapSamples(
        ChargingStation station,
        Guid? transactionId,
        int? connectorId,
        IEnumerable<MeterValue>? meterValues)
    {
        var readings = new List<Ocpp16TransactionSample>();
        if (meterValues is null)
        {
            return readings;
        }

        var allowedMeasurands = ParseAllowedMeasurands(station.Account?.Settings);
        foreach (var meter in meterValues)
        {
            var timestamp = Ocpp16ValueConversions.ToUtcTimestamp(meter.Timestamp);
            foreach (var sample in meter.SampledValue ?? [])
            {
                var reading = MapSample(sample, timestamp);
                if (reading is null)
                {
                    continue;
                }
                if (allowedMeasurands is not null && !allowedMeasurands.Contains(reading.Measurand))
                {
                    continue;
                }
                reading.ChargingStationId = station.Id;
                reading.TransactionId = transactionId;
                reading.ConnectorId = connectorId;
                readings.Add(reading);
            }
        }

        return readings;
    }

    private Ocpp16TransactionSample? MapSample(SampledValue sample, DateTime timestamp)
    {
        if (string.Equals(sample.Format, "SignedData", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(sample.Format) &&
             !string.Equals(sample.Format, "Raw", StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogWarning("Skipping meter reading with unsupported format {Format}.", sample.Format);
            return null;
        }

        if (!decimal.TryParse(
                sample.Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value)
            || Math.Abs(value) > MaxReading)
        {
            logger.LogWarning("Skipping meter reading with invalid value {Value}.", sample.Value);
            return null;
        }

        Measurand measurand;
        if (string.IsNullOrWhiteSpace(sample.Measurand))
        {
            measurand = Measurand.EnergyActiveImportRegister;
        }
        else if (!Ocpp16ValueConversions.TryMapEnum(sample.Measurand, out measurand))
        {
            logger.LogWarning("Skipping meter reading with unknown measurand {Measurand}.", sample.Measurand);
            return null;
        }

        var context = ReadingContext.SamplePeriodic;
        if (!string.IsNullOrWhiteSpace(sample.Context) &&
            !Ocpp16ValueConversions.TryMapEnum(sample.Context, out context))
        {
            context = ReadingContext.Other;
        }

        var location = MeasurementLocation.Outlet;
        if (!string.IsNullOrWhiteSpace(sample.Location) &&
            !Ocpp16ValueConversions.TryMapEnum(sample.Location, out location))
        {
            logger.LogWarning("Unknown measurement location {Location}, using default.", sample.Location);
            location = MeasurementLocation.Outlet;
        }

        MeasurementPhase? phase = null;
        if (!string.IsNullOrWhiteSpace(sample.Phase))
        {
            if (Ocpp16ValueConversions.TryMapEnum(sample.Phase, out MeasurementPhase parsedPhase))
            {
                phase = parsedPhase;
            }
            else
            {
                // Without its phase the reading would pass for the total of all phases.
                logger.LogWarning("Skipping meter reading with unknown phase {Phase}.", sample.Phase);
                return null;
            }
        }

        var (normalizedValue, unit) = UnitNormalizer.Normalize(value, sample.Unit, measurand);
        return new Ocpp16TransactionSample
        {
            Id = Guid.NewGuid(),
            Timestamp = timestamp,
            Measurand = measurand,
            Location = location,
            Context = context,
            Phase = phase,
            Value = normalizedValue,
            Unit = unit,
        };
    }

    private HashSet<Measurand>? ParseAllowedMeasurands(AccountSettings? settings)
    {
        if (settings is null || string.IsNullOrWhiteSpace(settings.AllowedMeasurands))
        {
            logger.LogWarning(
                "No allowed measurands are configured for this account, all sampled value will be stored.");
            return null;
        }

        var allowed = new HashSet<Measurand>();
        foreach (var entry in settings.AllowedMeasurands.Split(
                     ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<Measurand>(entry, true, out var measurand))
            {
                allowed.Add(measurand);
            }
            else
            {
                logger.LogWarning("Ignoring unknown measurand {Measurand} in the allowed measurands settings", entry);
            }
        }

        return allowed;
    }
}
