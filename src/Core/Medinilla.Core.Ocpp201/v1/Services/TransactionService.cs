using System.Collections.Immutable;
using System.Text.Json;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using IdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using IdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;
using TransactionSample = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.TransactionSample;

namespace Medinilla.Core.Ocpp201.v1.Services;

public class TransactionService(
    ILogger<ITransactionService> logger,
    MedinillaOcppDbContext context,
    AuthorizationAlgorithmFactory authFactory,
    IIdTokenService tokenService,
    IConsumptionService consumptionService,
    IApplicationEventEmitter eventEmitter,
    TransactionLifecycleEventMapper lifecycleEventMapper,
    ConflictRetry conflictRetry)
    : ITransactionService
{
    private TransactionEvent MapEvent(TransactionEventRequest request)
    {
        return new TransactionEvent
        {
            TransactionId = request.TransactionInfo.TransactionId,
            EventType = Enum.Parse<TransactionEventType>(request.EventType.ToString()),
            Timestamp = TimestampPrecision.TruncateToMicroseconds(request.Timestamp.ToUniversalTime()),
            TriggerReason = Enum.Parse<TransactionTriggerReason>(request.TriggerReason.ToString()),
            SeqNo = request.SeqNo,
            Offline = request.Offline,
            NumberOfPhasesUsed = request.NumberOfPhasesUsed,
            CableMaxCurrent = request.CableMaxCurrent,
            ReservationId = request.ReservationId,
            ChargingState = request.TransactionInfo.ChargingState.HasValue
                ? Enum.Parse<ChargingState>(request.TransactionInfo.ChargingState.Value.ToString())
                : null,
            TimeSpentCharging = request.TransactionInfo.TimeSpentCharging,
            StoppedReason = request.TransactionInfo.StoppedReason.HasValue
                ? Enum.Parse<TransactionStoppedReason>(request.TransactionInfo.StoppedReason.Value.ToString())
                : null,
            RemoteStartId = request.TransactionInfo.RemoteStartId,
            EvseId = request.Evse?.Id,
            ConnectorId = request.Evse?.ConnectorId,
        };
    }

    private HashSet<Measurand>? ParseAllowedMeasurands(AccountSettings? settings)
    {
        var allowed = new HashSet<Measurand>();

        if (settings is null || string.IsNullOrWhiteSpace(settings.AllowedMeasurands))
        {
            logger.LogWarning(
                "No allowed measurands are configured for this account, all sampled value will be stored.");
            return null;
        }

        foreach (var entry in settings.AllowedMeasurands.Split(
                     ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<Measurand>(entry, true, out var measurand))
            {
                allowed.Add(measurand);
            }
            else
            {
                logger.LogWarning("Ignoring unknown measurand {measurand} in the allowed measurands settings", entry);
            }
        }

        return allowed;
    }

    private IEnumerable<TransactionSample> MapSamples(
        IEnumerable<MeterValue>? meterValues,
        AccountSettings? settings,
        TransactionEvent @event)
    {
        if (meterValues is null)
        {
            return [];
        }

        var allowedMeasurands = ParseAllowedMeasurands(settings);

        return meterValues.SelectMany(meter => meter.SampledValue.Select(sample => new
            {
                Meter = meter,
                Sample = sample,
                Measurand = Enum.Parse<Measurand>(
                    (sample.Measurand ?? MeasurandEnum.EnergyActiveImportRegister).ToString()),
            }))
            .Where(x => allowedMeasurands?.Contains(x.Measurand) ?? true)
            .Select(x =>
            {
                var (value, unit) = UnitNormalizer.Normalize(
                    x.Sample.Value,
                    x.Sample.UnitOfMeasure?.Unit,
                    x.Measurand,
                    x.Sample.UnitOfMeasure?.Multiplier ?? 0);
                return new TransactionSample
                {
                    Id = Guid.NewGuid(),
                    ChargingStationId = @event.ChargingStationId,
                    TransactionEventId = @event.Id,
                    TransactionId = @event.TransactionId,
                    Timestamp = TimestampPrecision.TruncateToMicroseconds(x.Meter.Timestamp.ToUniversalTime()),
                    Measurand = x.Measurand,
                    Location = Enum.Parse<MeasurementLocation>(
                        (x.Sample.Location ?? LocationEnum.Outlet).ToString()),
                    Context = Enum.Parse<ReadingContext>(
                        (x.Sample.Context ?? ReadingContextEnum.SamplePeriodic).ToString()),
                    Phase = x.Sample.Phase.HasValue
                        ? Enum.Parse<MeasurementPhase>(x.Sample.Phase.Value.ToString())
                        : null,
                    Unit = unit,
                    Value = value,
                };
            });
    }

    private async Task<List<TransactionEvent>> LoadEvents(Guid chargingStationId, string transactionId)
    {
        var stored = await context.Set<TransactionEvent>()
            .Include(x => x.IdToken)
            .Where(x => x.ChargingStationId == chargingStationId && x.TransactionId == transactionId)
            .OrderBy(x => x.SeqNo)
            .ToListAsync();
        var local = context.Set<TransactionEvent>().Local
            .Where(x => x.ChargingStationId == chargingStationId && x.TransactionId == transactionId);
        return stored.Concat(local.Where(x => !stored.Contains(x))).ToList();
    }

    private Task<List<TransactionSample>> LoadSamples(Guid chargingStationId, string transactionId)
    {
        return context.Set<TransactionSample>()
            .Where(s => s.ChargingStationId == chargingStationId &&
                s.TransactionId == transactionId &&
                s.Measurand == Measurand.EnergyActiveImportRegister)
            .ToListAsync();
    }

    private Task<TransactionSnapshot?> LoadSnapshot(Guid chargingStationId, string transactionId)
    {
        return context.Set<TransactionSnapshot>()
            .FirstOrDefaultAsync(s => s.ChargingStationId == chargingStationId && s.TransactionId == transactionId);
    }

    private static bool IsTransactionComplete(IReadOnlyCollection<TransactionEvent> events)
    {
        var seqNoSet = events.Select(tx => tx.SeqNo).ToImmutableSortedSet();
        var isContinuous = seqNoSet.Count > 0 && (seqNoSet.Max - seqNoSet.Min + 1) == seqNoSet.Count;
        return events.Any(tx => tx.EventType == TransactionEventType.Started) &&
               events.Any(tx => tx.EventType == TransactionEventType.Ended) &&
               isContinuous;
    }

    public async Task<TransactionIngestionResult> IngestEvent(string clientIdentifier, TransactionEventRequest request)
    {
        var outcome = await conflictRetry.RunAsync(() => IngestAsync(clientIdentifier, request));

        if (outcome.WebhookEventType is not null && outcome.LifecycleSnapshot is not null)
        {
            var completedAtUtc = DateTimeOffset.UtcNow;
            await eventEmitter.TryEmitAsync(
                outcome.WebhookEventType,
                completedAtUtc,
                () => lifecycleEventMapper.Map(outcome.LifecycleSnapshot));
        }

        return outcome.Ingestion;
    }

    private async Task<IngestionWorkResult> IngestAsync(
        string clientIdentifier,
        TransactionEventRequest request)
    {
        var result = new TransactionEventResponse();
        var chargingStation = await LoadChargingStation(clientIdentifier);
        var transactionId = request.TransactionInfo.TransactionId;
        var transactionEvents = await LoadEvents(chargingStation.Id, transactionId);

        if (transactionEvents.Any(x => x.SeqNo == request.SeqNo))
        {
            logger.LogInformation(
                "{ci}: Transaction Event: SeqNo {sn} for {tx} already processed.",
                clientIdentifier,
                request.SeqNo,
                transactionId);
            return new IngestionWorkResult(
                new TransactionIngestionResult(result, WasNewlyIngested: false),
                null,
                null);
        }

        var @event = MapEvent(request);
        @event.ChargingStation = chargingStation;
        @event.ChargingStationId = chargingStation.Id;

        var token = await ResolveToken(chargingStation, transactionEvents, request, @event, result);

        context.Set<TransactionEvent>().Add(@event);
        transactionEvents.Add(@event);
        var newSamples = MapSamples(request.MeterValue, chargingStation.Account?.Settings, @event).ToList();
        context.Set<TransactionSample>().AddRange(newSamples);

        var snapshotUpdate = await UpdateSnapshot(chargingStation, @event, newSamples);

        if (@event.EventType == TransactionEventType.Ended)
        {
            LogFinalConsumption(clientIdentifier, request, snapshotUpdate.Consumption);
        }

        // one caveat: there's nothing guaranteeing us that the Ended event will come last
        // thus the check should be: ALL SEQUENCE NUMBERS PRESENT + "Ended" EVENT PRESENT + TOKEN IS TYPE "Central"
        if (IsTransactionComplete(transactionEvents)
            && token is not null
            && token.IdType == IdTokenType.Central)
        {
            await tokenService.ReleaseCentralToken(token);
        }

        return BuildResult(clientIdentifier, chargingStation, @event, snapshotUpdate, result);
    }

    private async Task<ChargingStation> LoadChargingStation(string clientIdentifier)
    {
        try
        {
            return await context.GetChargingStation(
                clientIdentifier,
                query => query
                    .Include(station => station.IdTokens)
                    .Include(station => station.Account)
                    .ThenInclude(account => account.Settings));
        }
        catch (AggregateRootNotFoundException)
        {
            logger.LogError("Transaction Event Error: Could not find charging station with id {ci}", clientIdentifier);
            throw;
        }
    }

    private async Task<IdToken?> ResolveToken(
        ChargingStation chargingStation,
        IReadOnlyCollection<TransactionEvent> transactionEvents,
        TransactionEventRequest request,
        TransactionEvent @event,
        TransactionEventResponse result)
    {
        var isTokenPresent = request.IdToken is not null;
        IdToken? token = isTokenPresent
            ? chargingStation.IdTokens.FindByToken(request.IdToken!.Token)
            : transactionEvents
                .FirstOrDefault(tx => tx.IdToken is not null)?.IdToken;

        if (isTokenPresent)
        {
            var authContext = AuthUtils.GenerateAuthContext(chargingStation, request.Evse?.Id, token);
            var authResult = await authFactory.RunAuthorization(authContext);
            @event.AuthorizationStatus = authResult.ToString();
            result.IdTokenInfo = new IdTokenInfo
            {
                Status = authResult.ToString(),
            };

            if (authResult != TokenAuthorizationStatus.Accepted)
            {
                logger.LogError(
                    "{ci}: Transaction Event: Authorization failed for tx={tx} status={authResult}",
                    chargingStation.ClientIdentifier,
                    @event.TransactionId,
                    authResult);
            }
        }

        if (token is null)
        {
            logger.LogError(
                "{ci}: Transaction Event: IdToken for this transaction could not be found tx={tx}",
                chargingStation.ClientIdentifier,
                @event.TransactionId);
        }
        else
        {
            @event.IdToken = token;
        }

        return token;
    }

    private async Task<SnapshotUpdate> UpdateSnapshot(
        ChargingStation chargingStation,
        TransactionEvent @event,
        IReadOnlyCollection<TransactionSample> newSamples)
    {
        var snapshot = await LoadSnapshot(chargingStation.Id, @event.TransactionId);
        if (snapshot is null)
        {
            snapshot = new TransactionSnapshot
            {
                Id = Guid.NewGuid(),
                ChargingStationId = chargingStation.Id,
                ChargingStation = chargingStation,
                TransactionId = @event.TransactionId,
            };
            context.Set<TransactionSnapshot>().Add(snapshot);
        }

        // Every event must change this row, so that parallel messages conflict and retry.
        snapshot.Version++;

        var isFirstEnd = @event.EventType == TransactionEventType.Ended && snapshot.EndedAt is null;
        if (@event.EventType == TransactionEventType.Started)
        {
            snapshot.StartedAt = @event.Timestamp;
        }
        else if (@event.EventType == TransactionEventType.Ended)
        {
            snapshot.EndedAt = @event.Timestamp;
        }

        if (snapshot.EndedAt is not null)
        {
            var storedSamples = await LoadSamples(chargingStation.Id, @event.TransactionId);
            snapshot.Consumption = await consumptionService.TryComputeConsumption(
                storedSamples.Concat(newSamples).ToList());
        }

        return new SnapshotUpdate(isFirstEnd, snapshot.Consumption);
    }

    private void LogFinalConsumption(
        string clientIdentifier,
        TransactionEventRequest request,
        decimal? consumption)
    {
        #if DEBUG
        if (consumption < 0)
        {
            if (!Directory.Exists("transactions"))
            {
                Directory.CreateDirectory("transactions");
            }
            File.WriteAllText(
                Path.Combine("transactions", $"tx_{request.TransactionInfo.TransactionId}.txt"),
                JsonSerializer.Serialize(request));
        }
        #endif

        logger.LogInformation(
            "{ci}: Transaction Event: Computed final consumption {cp} Wh for tx={tx}",
            clientIdentifier,
            consumption,
            request.TransactionInfo.TransactionId);
    }

    private static IngestionWorkResult BuildResult(
        string clientIdentifier,
        ChargingStation chargingStation,
        TransactionEvent @event,
        SnapshotUpdate snapshotUpdate,
        TransactionEventResponse result)
    {
        string? webhookEventType = null;
        TransactionLifecycleSnapshot? lifecycleSnapshot = null;
        var isStarted = @event.EventType == TransactionEventType.Started;

        if (isStarted || snapshotUpdate.IsFirstEnd)
        {
            webhookEventType = isStarted
                ? WebhookEventTypes.TransactionStarted
                : WebhookEventTypes.TransactionEnded;
            lifecycleSnapshot = new TransactionLifecycleSnapshot(
                clientIdentifier,
                chargingStation.AccountId,
                @event.TransactionId,
                isStarted ? null : snapshotUpdate.Consumption,
                @event.Timestamp);
        }

        return new IngestionWorkResult(
            new TransactionIngestionResult(result, WasNewlyIngested: true),
            webhookEventType,
            lifecycleSnapshot);
    }

    private sealed record IngestionWorkResult(
        TransactionIngestionResult Ingestion,
        string? WebhookEventType,
        TransactionLifecycleSnapshot? LifecycleSnapshot);

    private sealed record SnapshotUpdate(
        bool IsFirstEnd,
        decimal? Consumption);
}
