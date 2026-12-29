using System.Collections.Immutable;
using System.Globalization;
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

namespace Medinilla.Core.Ocpp201.v1.Services;

public class TransactionService(
    ILogger<ITransactionService> logger,
    MedinillaOcppDbContext context,
    AuthorizationAlgorithmFactory authFactory,
    IIdTokenService tokenService,
    IConsumptionService consumptionService,
    IApplicationEventEmitter eventEmitter,
    TransactionLifecycleEventMapper lifecycleEventMapper,
    ITransactionRecorder recorder,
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

    private List<SampleReading> MapSamples(
        IEnumerable<MeterValue>? meterValues,
        AccountSettings? settings)
    {
        var allowedMeasurands = ParseAllowedMeasurands(settings);

        return meterValues?.SelectMany(meter => meter.SampledValue.Select(sample => new
        {
            Meter = meter,
            Sample = sample,
            Measurand = Enum.Parse<Measurand>(
                (sample.Measurand ?? MeasurandEnum.EnergyActiveImportRegister).ToString()),
        }))
            .Where(x => allowedMeasurands?.Contains(x.Measurand) ?? true)
            .Select(x => new SampleReading(
                x.Meter.Timestamp.ToUniversalTime(),
                x.Measurand,
                Enum.Parse<MeasurementLocation>(
                    (x.Sample.Location ?? LocationEnum.Outlet).ToString()),
                Enum.Parse<ReadingContext>(
                    (x.Sample.Context ?? ReadingContextEnum.SamplePeriodic).ToString()),
                x.Sample.Phase.HasValue
                    ? Enum.Parse<MeasurementPhase>(x.Sample.Phase.Value.ToString())
                    : null,
                x.Sample.Value,
                x.Sample.UnitOfMeasure?.Unit,
                x.Sample.UnitOfMeasure?.Multiplier ?? 0))
            .ToList() ?? [];
    }

    private async Task<List<TransactionEvent>> LoadEvents(Guid chargingStationId, string transactionId)
    {
        context.ChangeTracker.DetectChanges();
        var query = context.Set<TransactionEvent>()
            .Include(x => x.IdToken)
            .Where(x => x.ChargingStationId == chargingStationId && x.TransactionId == transactionId);

        var stored = await query.ToListAsync();
        var local = context.Set<TransactionEvent>().Local
            .Where(x => x.ChargingStationId == chargingStationId && x.TransactionId == transactionId);
        return stored.Concat(local.Where(x => !stored.Contains(x))).ToList();
    }

    private async Task<List<TransactionSample>> LoadSamples(Guid chargingStationId, Guid transactionId)
    {
        context.ChangeTracker.DetectChanges();
        var stored = await context.Set<TransactionSample>()
            .Where(s => s.ChargingStationId == chargingStationId && s.TransactionId == transactionId)
            .ToListAsync();
        var local = context.Set<TransactionSample>().Local
            .Where(s => s.ChargingStationId == chargingStationId && s.TransactionId == transactionId);
        return stored.Concat(local.Where(s => !stored.Contains(s))).ToList();
    }

    private static bool IsEventPresent(IEnumerable<TransactionEvent> events, string transactionId, int seqNo)
    {
        return events.Any(x => x.TransactionId == transactionId && x.SeqNo == seqNo);
    }

    private static bool IsTransactionComplete(IEnumerable<TransactionEvent> events, string transactionId)
    {
        var txes = events
            .Where(tx => tx.TransactionId == transactionId).ToList();

        var seqNoSet = txes.Select(tx => tx.SeqNo).ToImmutableSortedSet();
        var isContinuous = seqNoSet.Count > 0 && (seqNoSet.Max - seqNoSet.Min + 1) == seqNoSet.Count;
        return txes.Any(tx => tx.EventType == TransactionEventType.Started) &&
               txes.Any(tx => tx.EventType == TransactionEventType.Ended) &&
               isContinuous;
    }

    private static TransactionStopReason MapStopReason(TransactionStoppedReason reason) =>
        Enum.TryParse<TransactionStopReason>(reason.ToString(), out var mapped)
            ? mapped
            : TransactionStopReason.Other;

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
        TransactionEventResponse result = new();
        ChargingStation chargingStation;
        AccountSettings? settings;

        try
        {
            chargingStation = await context.GetChargingStation(
                clientIdentifier,
                query => query
                    .Include(station => station.IdTokens)
                    .Include(station => station.Account)
                    .ThenInclude(account => account.Settings));
            settings = chargingStation.Account?.Settings;
        }
        catch (AggregateRootNotFoundException)
        {
            logger.LogError("Transaction Event Error: Could not find charging station with id {ci}", clientIdentifier);
            throw;
        }

        var transactionId = request.TransactionInfo.TransactionId;
        var transactionEvents = await LoadEvents(chargingStation.Id, transactionId);

        if (IsEventPresent(transactionEvents, transactionId, request.SeqNo))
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
        var isStarted = @event.EventType == TransactionEventType.Started;
        var isEnded = @event.EventType == TransactionEventType.Ended;

        var isTokenPresent = request.IdToken is not null;
        IdToken? token = isTokenPresent
            ? chargingStation.IdTokens.FindByToken(request.IdToken!.Token)
            : transactionEvents
                .FirstOrDefault(tx =>
                    tx.TransactionId == transactionId &&
                    tx.IdToken is not null)?.IdToken;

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
                    clientIdentifier,
                    request.TransactionInfo.TransactionId,
                    authResult);
            }
        }

        if (token is null)
        {
            logger.LogError(
                "{ci}: Transaction Event: IdToken for this transaction could not be found tx={tx}",
                clientIdentifier,
                request.TransactionInfo.TransactionId);
        }
        else
        {
            @event.IdToken = token;
        }

        @event.ChargingStation = chargingStation;
        @event.ChargingStationId = chargingStation.Id;
        context.Set<TransactionEvent>().Add(@event);
        transactionEvents.Add(@event);

        var startOutcome = await recorder.StartAsync(new TransactionStarted(
            chargingStation.Id,
            OcppProtocols.Ocpp201,
            transactionId,
            null,
            request.Evse?.Id,
            request.Evse?.ConnectorId,
            isEnded ? null : request.IdToken?.Token,
            token?.Id,
            isEnded ? null : @event.AuthorizationStatus,
            isStarted ? @event.Timestamp : null,
            null));
        var transaction = startOutcome.Transaction;
        var wasEnded = transaction.EndedAt is not null;

        var samples = MapSamples(request.MeterValue, settings);
        await recorder.RecordSamplesAsync(new SamplesReported(
            chargingStation.Id,
            transaction.Id,
            request.Evse?.Id,
            request.Evse?.ConnectorId,
            samples));

        decimal? lifecycleConsumptionWh = null;
        if (isEnded || wasEnded)
        {
            var transactionSamples = await LoadSamples(chargingStation.Id, transaction.Id);
            var consumption = await consumptionService.TryComputeConsumption(transactionSamples);

            if (isEnded)
            {
                lifecycleConsumptionWh = consumption;

                #if DEBUG
                if (lifecycleConsumptionWh < 0)
                {
                    if (!Directory.Exists("transactions"))
                    {
                        Directory.CreateDirectory("transactions");
                    }
                    File.WriteAllText(Path.Combine("transactions", $"tx_{transactionId}.txt"), JsonSerializer.Serialize(request));
                }
                #endif

                logger.LogInformation(
                    "{ci}: Transaction Event: Computed final consumption {cp} Wh for tx={tx}",
                    clientIdentifier,
                    consumption,
                    request.TransactionInfo.TransactionId);
            }

            await recorder.StopAsync(new TransactionStopped(
                chargingStation.Id,
                transaction.Id,
                null,
                null,
                null,
                null,
                isEnded ? @event.Timestamp : null,
                null,
                consumption,
                isEnded && @event.StoppedReason.HasValue
                    ? MapStopReason(@event.StoppedReason.Value)
                    : null,
                isEnded ? @event.StoppedReason?.ToString() : null,
                isEnded ? request.IdToken?.Token : null,
                null,
                false,
                null));
        }

        // one caveat: there's nothing guaranteeing us that the Ended event will come last
        // thus the check should be: ALL SEQUENCE NUMBERS PRESENT + "Ended" EVENT PRESENT + TOKEN IS TYPE "Central"
        if (IsTransactionComplete(transactionEvents, transactionId)
            && token is not null
            && token.IdType == IdTokenType.Central)
        {
            await tokenService.ReleaseCentralToken(token);
        }

        string? webhookEventType = null;
        TransactionLifecycleSnapshot? lifecycleSnapshot = null;
        if (isStarted || (isEnded && !wasEnded))
        {
            webhookEventType = isStarted
                ? WebhookEventTypes.TransactionStarted
                : WebhookEventTypes.TransactionEnded;
            var publicId = string.IsNullOrEmpty(transaction.WireId)
                ? transaction.Number.ToString(CultureInfo.InvariantCulture)
                : transaction.WireId;
            lifecycleSnapshot = new TransactionLifecycleSnapshot(
                clientIdentifier,
                chargingStation.AccountId,
                publicId,
                isStarted ? null : lifecycleConsumptionWh,
                @event.Timestamp,
                transaction.ReviewReason?.ToString());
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
}
