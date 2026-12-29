using System.Collections.Immutable;
using System.Text.Json;
using Medinilla.Core.Ocpp201.Events;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using Medinilla.Core.Ocpp201.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Microsoft.Extensions.Logging;
using ChargingStation = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargingStation;
using IdToken = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization.IdToken;
using IdTokenType = Medinilla.Core.Ocpp201.DataAccess.Relational.Enums.IdTokenType;

namespace Medinilla.Core.Ocpp201.v1.Services;

public class TransactionService(
    ILogger<ITransactionService> logger,
    MedinillaOcppDbContext context,
    AuthorizationAlgorithmFactory authFactory,
    IIdTokenService tokenService,
    IConsumptionService consumptionService,
    IApplicationEventEmitter eventEmitter,
    TransactionLifecycleEventMapper lifecycleEventMapper)
    : ITransactionService
{
    private TransactionEvent MapEvent(TransactionEventRequest request)
    {
        return new TransactionEvent
        {
            TransactionId = request.TransactionInfo.TransactionId,
            EventType = Enum.Parse<TransactionEventType>(request.EventType.ToString()),
            Timestamp = request.Timestamp.ToUniversalTime(),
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
    
    private decimal NormalizeSampleValue(SampledValue sample)
    {
        var multiplier = sample.UnitOfMeasure?.Multiplier ?? 0;
        var unitFactor = sample.UnitOfMeasure?.Unit == "kWh" ? 1000m : 1m;
        var value = sample.Value;
        // The charger controls the multiplier. 57 steps take any decimal to zero or overflow.
        var steps = Math.Min(Math.Abs((long)multiplier), 57);
        for (var i = 0; i < steps; i++)
        {
            value = multiplier > 0 ? value * 10m : value / 10m;
        }
        return value * unitFactor;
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

    private ICollection<TransactionSample> MapSamples(
        ChargingStation chargingStation,
        string transactionId,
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
            .Where(x => allowedMeasurands?.Contains(x.Measurand) ?? true )
            .Select(x => new TransactionSample
            {
                TransactionId = transactionId,
                Timestamp = x.Meter.Timestamp.ToUniversalTime(),
                Measurand = x.Measurand,
                Location = Enum.Parse<MeasurementLocation>(
                    (x.Sample.Location ?? LocationEnum.Outlet).ToString()),
                Context = Enum.Parse<ReadingContext>(
                    (x.Sample.Context ?? ReadingContextEnum.SamplePeriodic).ToString()),
                Phase = x.Sample.Phase.HasValue
                    ? Enum.Parse<MeasurementPhase>(x.Sample.Phase.Value.ToString())
                    : null,
                Value = NormalizeSampleValue(x.Sample),
                ChargingStation = chargingStation
            }).ToList() ?? [];
    }

    private bool IsEventPresent(ChargingStation cs, string transactionId, int seqNo)
    {
        return cs.TransactionEvents.Any(x => x.TransactionId == transactionId && x.SeqNo == seqNo);
    }

    private bool IsTransactionComplete(ChargingStation cs, string transactionId)
    {
        var txes = cs.TransactionEvents
            .Where(tx => tx.TransactionId == transactionId).ToList();

        var seqNoSet = txes.Select(tx => tx.SeqNo).ToImmutableSortedSet();
        var isContinuous = seqNoSet.Count > 0 && (seqNoSet.Max - seqNoSet.Min + 1) == seqNoSet.Count;
        return txes.Any(tx => tx.EventType == TransactionEventType.Started) &&
               txes.Any(tx => tx.EventType == TransactionEventType.Ended) &&
               isContinuous;
    }
    
    public async Task<TransactionIngestionResult> IngestEvent(string clientIdentifier, TransactionEventRequest request)
    {
        TransactionEventResponse result = new();
        ChargingStation chargingStation;
        AccountSettings? settings;
        
        try
        {
            chargingStation = await context.GetChargingStation(clientIdentifier);
            settings = chargingStation.Account?.Settings;
        }
        catch (AggregateRootNotFoundException e)
        {
            logger.LogError("Transaction Event Error: Could not find charging station with id {ci}", clientIdentifier);
            throw; // just let the caller take care of this
        }

        // first validate for double events
        if (IsEventPresent(chargingStation, request.TransactionInfo.TransactionId, request.SeqNo))
        {
            logger.LogInformation(
                "{ci}: Transaction Event: SeqNo {sn} for {tx} already processed.",
                clientIdentifier,
                request.SeqNo,
                request.TransactionInfo.TransactionId);
            return new TransactionIngestionResult(result, WasNewlyIngested: false);
        }
        
        var @event = MapEvent(request);
        
        var isTokenPresent = request.IdToken is not null;
        IdToken? token = isTokenPresent
            ? chargingStation.IdTokens.FindByToken(request.IdToken!.Token)
            : chargingStation.TransactionEvents
                .FirstOrDefault(tx =>
                    tx.TransactionId == request.TransactionInfo.TransactionId &&
                    tx.IdToken is not null)?.IdToken;

        if (isTokenPresent)
        {
            var authContext = AuthUtils.GenerateAuthContext(chargingStation, request.Evse?.Id, token);
            var authResult = await authFactory.RunAuthorization(authContext);
            @event.AuthorizationStatus = authResult;
            result.IdTokenInfo = new IdTokenInfo
            {
                Status = authResult,
            };

            if (authResult != AuthorizeStatus.Accepted)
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
        
        @event.Samples = MapSamples(chargingStation, request.TransactionInfo.TransactionId, request.MeterValue, settings);
        
        chargingStation.TransactionEvents.Add(@event);

        decimal? lifecycleConsumptionWh = null;
        var snapshot = chargingStation.TransactionSnapshots
            .FirstOrDefault(s => s.TransactionId == request.TransactionInfo.TransactionId);
        var wasEnded = snapshot?.EndedAt is not null;

        if (snapshot is null)
        {
            snapshot = new TransactionSnapshot
            {
                TransactionId = request.TransactionInfo.TransactionId,
            };
            chargingStation.TransactionSnapshots.Add(snapshot);
        }

        if (@event.EventType == TransactionEventType.Started)
        {
            snapshot.StartedAt = @event.Timestamp;
        }
        else if (@event.EventType == TransactionEventType.Ended)
        {
            snapshot.EndedAt = @event.Timestamp;
        }

        if (@event.EventType == TransactionEventType.Ended || wasEnded)
        {
            // Track the incoming samples before reading the station's inverse collection.
            context.ChangeTracker.DetectChanges();
            var samples = chargingStation.TransactionSamples
                .Where(s => s.TransactionId == request.TransactionInfo.TransactionId);

            snapshot.Consumption = await consumptionService.TryComputeConsumption(samples);

            if (@event.EventType == TransactionEventType.Ended)
            {
                lifecycleConsumptionWh = snapshot.Consumption;

                #if DEBUG
                if (lifecycleConsumptionWh < 0)
                {
                    if (!Directory.Exists("transactions"))
                    {
                        Directory.CreateDirectory("transactions");
                    }
                    File.WriteAllText(Path.Combine("transactions", $"tx_{snapshot.TransactionId}.txt"), JsonSerializer.Serialize(request));
                }
                #endif

                logger.LogInformation(
                    "{ci}: Transaction Event: Computed final consumption {cp} Wh for tx={tx}",
                    clientIdentifier,
                    snapshot.Consumption,
                    request.TransactionInfo.TransactionId);
            }
        }
        
        
        // if this is the end then we should free the token now
        // one caveat: there's nothing guaranteeing us that the Ended event will come last
        // thus the check should be: ALL SEQUENCE NUMBERS PRESENT + "Ended" EVENT PRESENT + TOKEN IS TYPE "Central"
        if (IsTransactionComplete(chargingStation, request.TransactionInfo.TransactionId) 
            && token is not null
            && token.IdType == IdTokenType.Central)
        {
            await tokenService.ReleaseCentralToken(token);
        }
        
        await context.SaveChangesAsync();

        if (@event.EventType == TransactionEventType.Started
            || (@event.EventType == TransactionEventType.Ended && !wasEnded))
        {
            var eventType = @event.EventType == TransactionEventType.Started
                ? WebhookEventTypes.TransactionStarted
                : WebhookEventTypes.TransactionEnded;

            var lifecycleSnapshot = new TransactionLifecycleSnapshot(
                clientIdentifier,
                chargingStation.AccountId,
                request.TransactionInfo.TransactionId,
                lifecycleConsumptionWh,
                @event.Timestamp);

            var completedAtUtc = DateTimeOffset.UtcNow;
            await eventEmitter.TryEmitAsync(
                eventType,
                completedAtUtc,
                () => lifecycleEventMapper.Map(lifecycleSnapshot));
        }
        
        return new TransactionIngestionResult(result, WasNewlyIngested: true);
    }
}