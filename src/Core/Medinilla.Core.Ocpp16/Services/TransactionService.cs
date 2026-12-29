using System.Globalization;
using System.Text.Json;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using DbIdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class TransactionService(
    ILogger<TransactionService> logger,
    MedinillaOcppDbContext context,
    AuthorizationAlgorithmFactory authFactory,
    IIdTokenService tokenService,
    IApplicationEventEmitter eventEmitter,
    TransactionLifecycleEventMapper lifecycleEventMapper,
    ITransactionRecorder recorder,
    ConflictRetry conflictRetry) : ITransactionService
{
    // Leaves room for the conversion from kilo units.
    private const decimal MaxReading = 1_000_000_000_000_000_000m;

    public async Task<AuthorizeResponse> Authorize(string clientIdentifier, AuthorizeRequest request)
    {
        var station = await LoadStationAsync(clientIdentifier);
        var (token, tokenStatus) = await AuthorizeTokenAsync(station, request.IdTag, evseId: null);
        return new AuthorizeResponse
        {
            IdTagInfo = BuildIdTagInfo(MapStatus(tokenStatus), token?.ExpiryDate),
        };
    }

    public async Task<StartTransactionResponse> StartTransaction(
        string clientIdentifier,
        StartTransactionRequest request)
    {
        var result = await conflictRetry.RunAsync(async () =>
        {
            var station = await LoadStationAsync(clientIdentifier);
            var timestamp = ToUtcTimestamp(request.Timestamp);
            var startKey = BuildStartKey(request.ConnectorId, request.IdTag, timestamp, request.MeterStart);
            var existing = await FindByStartKeyAsync(station.Id, startKey);
            if (existing is not null)
            {
                var existingToken = existing.IdTokenId.HasValue
                    ? station.IdTokens.FirstOrDefault(token => token.Id == existing.IdTokenId.Value)
                    : null;
                return new StartWorkResult(
                    existing,
                    station.AccountId,
                    WasNew: false,
                    ParseStatus(existing.AuthorizationStatus),
                    existingToken?.ExpiryDate);
            }

            var (token, tokenStatus) = await AuthorizeTokenAsync(station, request.IdTag, request.ConnectorId);
            var status = MapStatus(tokenStatus);

            var openTransactions = await LoadOpenTransactionsAsync(station.Id);
            foreach (var open in openTransactions.Where(transaction =>
                         transaction.ConnectorId == request.ConnectorId &&
                         transaction.StartedAt.HasValue &&
                         transaction.StartedAt.Value <= timestamp))
            {
                if (open.ReviewReason != TransactionReviewReason.SupersededByNewStart)
                {
                    open.ReviewReason = TransactionReviewReason.SupersededByNewStart;
                    open.Version++;
                }
            }

            var startOutcome = await recorder.StartAsync(new TransactionStarted(
                station.Id,
                OcppProtocols.Ocpp16,
                WireId: null,
                StartKey: startKey,
                EvseId: null,
                ConnectorId: request.ConnectorId,
                PresentedToken: request.IdTag,
                IdTokenId: token?.Id,
                AuthorizationStatus: status.ToString(),
                StartedAt: timestamp,
                MeterStartWh: request.MeterStart));

            return new StartWorkResult(
                startOutcome.Transaction,
                station.AccountId,
                startOutcome.WasNew,
                status,
                token?.ExpiryDate);
        });

        if (result.WasNew)
        {
            var transaction = result.Transaction;
            var snapshot = new TransactionLifecycleSnapshot(
                clientIdentifier,
                result.AccountId,
                transaction.Number.ToString(CultureInfo.InvariantCulture),
                ConsumptionWh: null,
                transaction.StartedAt ?? ToUtcTimestamp(request.Timestamp),
                transaction.ReviewReason?.ToString());
            await eventEmitter.TryEmitAsync(
                WebhookEventTypes.TransactionStarted,
                DateTimeOffset.UtcNow,
                () => lifecycleEventMapper.Map(snapshot));
        }

        return new StartTransactionResponse
        {
            IdTagInfo = BuildIdTagInfo(result.Status, result.ExpiryDate),
            TransactionId = result.Transaction.Number,
        };
    }

    public async Task<MeterValuesResponse> MeterValues(string clientIdentifier, MeterValuesRequest request)
    {
        await conflictRetry.RunAsync(async () =>
        {
            var station = await LoadStationAsync(clientIdentifier);
            var meterValues = request.MeterValue ?? [];
            var samples = MapSamples(meterValues, station.Account?.Settings);
            Transaction? linked = null;

            if (request.TransactionId is > 0)
            {
                linked = await FindByNumberAsync(station.Id, request.TransactionId.Value);
                if (linked is null)
                {
                    logger.LogWarning(
                        "{ClientIdentifier}: MeterValues referenced unknown transaction {TransactionId}.",
                        clientIdentifier,
                        request.TransactionId);
                }
            }
            else if (request.TransactionId == -1)
            {
                var messageTimestamp = GetMessageTimestamp(meterValues);
                var candidates = await FindMeterValueCandidatesAsync(
                    station.Id,
                    request.ConnectorId,
                    messageTimestamp);
                if (candidates.Count == 1)
                {
                    linked = candidates[0];
                }
            }

            if (linked is not null && request.TransactionId > 0 && !linked.IdConfirmed)
            {
                linked.IdConfirmed = true;
                linked.Version++;
            }

            await recorder.RecordSamplesAsync(new SamplesReported(
                station.Id,
                linked?.Id,
                EvseId: null,
                request.ConnectorId,
                samples));
            return 0;
        });

        return new MeterValuesResponse();
    }

    public async Task<StopTransactionResponse> StopTransaction(
        string clientIdentifier,
        StopTransactionRequest request)
    {
        var hasIdTag = !string.IsNullOrWhiteSpace(request.IdTag);
        var result = await conflictRetry.RunAsync(async () =>
        {
            var station = await LoadStationAsync(clientIdentifier);
            var timestamp = ToUtcTimestamp(request.Timestamp);
            var meterStop = request.MeterStop;

            var stopKey = BuildStopKey(
                request.TransactionId,
                hasIdTag ? request.IdTag : null,
                timestamp,
                meterStop);
            // A merged stop leaves no open transaction behind, so its retry would otherwise look like a new stop.
            var replayed = await FindByStopKeyAsync(station.Id, stopKey);

            Transaction? target = null;
            List<Transaction>? stopCandidates = null;
            List<Transaction> matchingCandidates = [];
            if (replayed is null && request.TransactionId == -1)
            {
                stopCandidates = await FindStopCandidatesAsync(station.Id, timestamp, meterStop);
                if (hasIdTag)
                {
                    matchingCandidates = stopCandidates
                        .Where(candidate => SameToken(candidate.PresentedToken, request.IdTag!))
                        .ToList();
                }
                if (hasIdTag && matchingCandidates.Count == 1)
                {
                    target = matchingCandidates[0];
                }
            }
            else if (replayed is null && request.TransactionId > 0)
            {
                target = await FindByNumberAsync(station.Id, request.TransactionId);
                if (target is null)
                {
                    logger.LogWarning(
                        "{ClientIdentifier}: StopTransaction referenced unknown transaction {TransactionId}.",
                        clientIdentifier,
                        request.TransactionId);
                }
            }

            DbIdToken? stopToken = null;
            TokenAuthorizationStatus tokenStatus = TokenAuthorizationStatus.Invalid;
            var connectorId = (target ?? replayed)?.ConnectorId;
            if (connectorId is null && stopCandidates is { Count: 1 })
            {
                connectorId = stopCandidates[0].ConnectorId;
            }
            if (hasIdTag)
            {
                (stopToken, tokenStatus) = await AuthorizeTokenAsync(station, request.IdTag!, connectorId);
            }
            var status = hasIdTag ? MapStatus(tokenStatus) : (AuthorizeStatusEnum?)null;
            var expiryDate = stopToken?.ExpiryDate;

            if (replayed is not null)
            {
                return new StopWorkResult(
                    replayed,
                    station.AccountId,
                    WasNewlyEnded: false,
                    status,
                    expiryDate,
                    timestamp);
            }

            if (target is not null)
            {
                if (target.EndedAt is null)
                {
                    var (reason, rawReason) = MapStopReason(request.Reason);
                    var backwards = target.MeterStartWh.HasValue && meterStop < target.MeterStartWh.Value;
                    decimal? energy = target.MeterStartWh.HasValue && !backwards
                        ? meterStop - target.MeterStartWh.Value
                        : null;

                    // The real stop answers the doubt that led to these two.
                    if (target.ReviewReason is TransactionReviewReason.SupersededByNewStart
                        or TransactionReviewReason.PossibleMissedStop)
                    {
                        target.ReviewReason = null;
                    }

                    var outcome = await recorder.StopAsync(new TransactionStopped(
                        station.Id,
                        target.Id,
                        WireId: null,
                        StopKey: request.TransactionId == -1 ? stopKey : null,
                        Protocol: OcppProtocols.Ocpp16,
                        ConnectorId: null,
                        EndedAt: timestamp,
                        MeterStopWh: meterStop,
                        EnergyWh: energy,
                        StopReason: reason,
                        RawStopReason: rawReason,
                        StopToken: hasIdTag ? request.IdTag : null,
                        // Whoever stops a charge must not become the one who pays for it.
                        IdTokenId: null,
                        IdConfirmed: request.TransactionId > 0,
                        ReviewReason: backwards ? TransactionReviewReason.MeterWentBackwards : null,
                        PreserveExistingStop: true));

                    var samples = MapSamples(request.TransactionData, station.Account?.Settings);
                    await recorder.RecordSamplesAsync(new SamplesReported(
                        station.Id,
                        target.Id,
                        EvseId: null,
                        target.ConnectorId,
                        samples));

                    if (outcome.WasNewlyEnded)
                    {
                        foreach (var centralToken in CentralTokens(station, target, stopToken))
                        {
                            await tokenService.ReleaseCentralToken(centralToken);
                        }
                    }

                    return new StopWorkResult(
                        target,
                        station.AccountId,
                        outcome.WasNewlyEnded,
                        status,
                        expiryDate,
                        timestamp);
                }

                var sameTime = target.EndedAt == timestamp;
                var sameValue = target.MeterStopWh == meterStop;
                if (!sameTime || !sameValue)
                {
                    await recorder.StopAsync(new TransactionStopped(
                        station.Id,
                        target.Id,
                        WireId: null,
                        StopKey: null,
                        Protocol: OcppProtocols.Ocpp16,
                        ConnectorId: null,
                        EndedAt: timestamp,
                        MeterStopWh: meterStop,
                        EnergyWh: null,
                        StopReason: null,
                        RawStopReason: null,
                        StopToken: null,
                        IdTokenId: null,
                        IdConfirmed: false,
                        ReviewReason: TransactionReviewReason.ConflictingStop,
                        PreserveExistingStop: true));
                }

                return new StopWorkResult(
                    target,
                    station.AccountId,
                    WasNewlyEnded: false,
                    status,
                    expiryDate,
                    target.EndedAt ?? timestamp);
            }

            var reviewReason = request.TransactionId == -1
                ? TransactionReviewReason.StopWithoutId
                : TransactionReviewReason.UnknownTransactionId;
            if (request.TransactionId == -1 &&
                stopCandidates is { Count: 1 } &&
                matchingCandidates.Count == 0)
            {
                var missed = stopCandidates[0];
                if (missed.ReviewReason != TransactionReviewReason.PossibleMissedStop)
                {
                    missed.ReviewReason = TransactionReviewReason.PossibleMissedStop;
                    missed.Version++;
                }
            }

            var (stopReason, rawStopReason) = MapStopReason(request.Reason);
            var unmatched = await recorder.StopAsync(new TransactionStopped(
                station.Id,
                TransactionId: null,
                WireId: null,
                StopKey: stopKey,
                Protocol: OcppProtocols.Ocpp16,
                ConnectorId: null,
                EndedAt: timestamp,
                MeterStopWh: meterStop,
                EnergyWh: null,
                StopReason: stopReason,
                RawStopReason: rawStopReason,
                StopToken: hasIdTag ? request.IdTag : null,
                IdTokenId: null,
                IdConfirmed: false,
                ReviewReason: reviewReason,
                PreserveExistingStop: true));

            return new StopWorkResult(
                unmatched.Transaction,
                station.AccountId,
                unmatched.WasNewlyEnded,
                status,
                expiryDate,
                timestamp);
        });

        if (result.WasNewlyEnded)
        {
            var transaction = result.Transaction;
            if (transaction.EnergyWh.HasValue)
            {
                logger.LogInformation(
                    "{ci}: StopTransaction: Computed final consumption {cp} Wh for tx={tx}",
                    clientIdentifier,
                    transaction.EnergyWh,
                    transaction.Number);
            }
            else
            {
                logger.LogWarning(
                    "{ci}: StopTransaction: Final consumption is unknown for tx={tx} ({reason})",
                    clientIdentifier,
                    transaction.Number,
                    transaction.ReviewReason?.ToString() ?? "no start reading");
            }

            var snapshot = new TransactionLifecycleSnapshot(
                clientIdentifier,
                result.AccountId,
                transaction.Number.ToString(CultureInfo.InvariantCulture),
                transaction.EnergyWh,
                transaction.EndedAt ?? result.EndedAtUtc,
                transaction.ReviewReason?.ToString());
            await eventEmitter.TryEmitAsync(
                WebhookEventTypes.TransactionEnded,
                DateTimeOffset.UtcNow,
                () => lifecycleEventMapper.Map(snapshot));
        }

        return new StopTransactionResponse
        {
            IdTagInfo = hasIdTag && result.Status.HasValue
                ? BuildIdTagInfo(result.Status.Value, result.ExpiryDate)
                : null,
        };
    }

    private Task<ChargingStation> LoadStationAsync(string clientIdentifier) =>
        context.GetChargingStation(
            clientIdentifier,
            query => query
                .Include(station => station.IdTokens)
                .Include(station => station.AuthorizationDetails)
                .Include(station => station.Account)
                .ThenInclude(account => account.Settings));

    private async Task<(DbIdToken? Token, TokenAuthorizationStatus Status)> AuthorizeTokenAsync(
        ChargingStation station,
        string idTag,
        int? evseId)
    {
        var token = station.IdTokens.FindByToken(idTag);
        var authContext = AuthUtils.GenerateAuthContext(station, evseId, token);
        try
        {
            return (token, await authFactory.RunAuthorization(authContext));
        }
        catch (Exception ex) when (ex is OcppAuthorizationException or JsonException)
        {
            // An error reply would make the charger retry and finally drop the transaction.
            logger.LogError(
                ex,
                "{ClientIdentifier}: The authorization settings cannot be read; answering Invalid.",
                station.ClientIdentifier);
            return (token, TokenAuthorizationStatus.Invalid);
        }
    }

    private static AuthorizeStatusEnum MapStatus(TokenAuthorizationStatus status) => status switch
    {
        TokenAuthorizationStatus.Accepted => AuthorizeStatusEnum.Accepted,
        TokenAuthorizationStatus.Blocked => AuthorizeStatusEnum.Blocked,
        TokenAuthorizationStatus.Expired => AuthorizeStatusEnum.Expired,
        TokenAuthorizationStatus.ConcurrentTx => AuthorizeStatusEnum.ConcurrentTx,
        TokenAuthorizationStatus.Unknown => AuthorizeStatusEnum.Invalid,
        TokenAuthorizationStatus.Invalid => AuthorizeStatusEnum.Invalid,
        TokenAuthorizationStatus.NoCredit => AuthorizeStatusEnum.Blocked,
        TokenAuthorizationStatus.NotAllowedTypeEVSE => AuthorizeStatusEnum.Blocked,
        TokenAuthorizationStatus.NotAtThisLocation => AuthorizeStatusEnum.Blocked,
        TokenAuthorizationStatus.NotAtThisTime => AuthorizeStatusEnum.Blocked,
        _ => AuthorizeStatusEnum.Invalid,
    };

    private static AuthorizeStatusEnum ParseStatus(string? status) =>
        Enum.TryParse<AuthorizeStatusEnum>(status, ignoreCase: true, out var parsed) &&
        Enum.IsDefined(parsed)
            ? parsed
            : AuthorizeStatusEnum.Invalid;

    private static IdTagInfo BuildIdTagInfo(AuthorizeStatusEnum status, DateTime? expiryDate) => new()
    {
        Status = status,
        ExpiryDate = AsUtc(expiryDate),
    };

    private static DateTime? AsUtc(DateTime? value) => value?.Kind switch
    {
        null => null,
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.Value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc),
    };

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static DateTime ToUtcTimestamp(DateTime value) =>
        TimestampPrecision.TruncateToMicroseconds(ToUtc(value));

    private static bool SameToken(string? stored, string incoming) =>
        IdToken.NormalizeToken(stored ?? string.Empty) == IdToken.NormalizeToken(incoming);

    private async Task<Transaction?> FindByStartKeyAsync(Guid stationId, string startKey)
    {
        var local = context.Set<Transaction>().Local
            .FirstOrDefault(transaction =>
                transaction.ChargingStationId == stationId && transaction.StartKey == startKey);
        if (local is not null)
        {
            return local;
        }

        return await context.Set<Transaction>()
            .FirstOrDefaultAsync(transaction =>
                transaction.ChargingStationId == stationId && transaction.StartKey == startKey);
    }

    private Task<Transaction?> FindByStopKeyAsync(Guid stationId, string stopKey) =>
        context.Set<Transaction>().FirstOrDefaultAsync(transaction =>
            transaction.ChargingStationId == stationId && transaction.StopKey == stopKey);

    // Unmatched stops have a number too, but no charger was ever given it.
    private async Task<Transaction?> FindByNumberAsync(Guid stationId, int number)
    {
        var local = context.Set<Transaction>().Local
            .FirstOrDefault(transaction =>
                transaction.ChargingStationId == stationId &&
                transaction.Protocol == OcppProtocols.Ocpp16 &&
                transaction.StartKey != null &&
                transaction.Number == number);
        if (local is not null)
        {
            return local;
        }

        return await context.Set<Transaction>()
            .FirstOrDefaultAsync(transaction =>
                transaction.ChargingStationId == stationId &&
                transaction.Protocol == OcppProtocols.Ocpp16 &&
                transaction.StartKey != null &&
                transaction.Number == number);
    }

    private async Task<List<Transaction>> LoadOpenTransactionsAsync(Guid stationId)
    {
        var stored = await context.Set<Transaction>()
            .Where(transaction =>
                transaction.ChargingStationId == stationId &&
                transaction.Protocol == OcppProtocols.Ocpp16 &&
                transaction.EndedAt == null)
            .ToListAsync();
        var local = context.Set<Transaction>().Local
            .Where(transaction =>
                transaction.ChargingStationId == stationId &&
                transaction.Protocol == OcppProtocols.Ocpp16 &&
                transaction.EndedAt == null &&
                !stored.Contains(transaction));
        stored.AddRange(local);
        return stored;
    }

    private async Task<List<Transaction>> FindStopCandidatesAsync(
        Guid stationId,
        DateTime stopTimestamp,
        decimal meterStop)
    {
        var open = await LoadOpenTransactionsAsync(stationId);
        return open
            .Where(transaction =>
                !transaction.IdConfirmed &&
                transaction.ReviewReason != TransactionReviewReason.SupersededByNewStart &&
                transaction.StartedAt.HasValue &&
                transaction.StartedAt.Value <= stopTimestamp &&
                transaction.MeterStartWh.HasValue &&
                transaction.MeterStartWh.Value <= meterStop)
            .ToList();
    }

    private async Task<List<Transaction>> FindMeterValueCandidatesAsync(
        Guid stationId,
        int connectorId,
        DateTime timestamp)
    {
        var open = await LoadOpenTransactionsAsync(stationId);
        return open
            .Where(transaction =>
                !transaction.IdConfirmed &&
                transaction.ReviewReason != TransactionReviewReason.SupersededByNewStart &&
                transaction.ConnectorId == connectorId &&
                transaction.StartedAt.HasValue &&
                transaction.StartedAt.Value <= timestamp)
            .ToList();
    }

    private static DateTime GetMessageTimestamp(IReadOnlyCollection<MeterValue>? meterValues) =>
        meterValues is null || meterValues.Count == 0
            ? DateTime.UtcNow
            : meterValues.Min(meter => ToUtcTimestamp(meter.Timestamp));

    private List<SampleReading> MapSamples(IEnumerable<MeterValue>? meterValues, AccountSettings? settings)
    {
        var readings = new List<SampleReading>();
        if (meterValues is null)
        {
            return readings;
        }

        var allowedMeasurands = ParseAllowedMeasurands(settings);
        foreach (var meter in meterValues)
        {
            var timestamp = ToUtcTimestamp(meter.Timestamp);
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
                readings.Add(reading);
            }
        }

        return readings;
    }

    private SampleReading? MapSample(SampledValue sample, DateTime timestamp)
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
        else if (!TryMapEnum(sample.Measurand, out measurand))
        {
            logger.LogWarning("Skipping meter reading with unknown measurand {Measurand}.", sample.Measurand);
            return null;
        }

        var context = ReadingContext.SamplePeriodic;
        if (!string.IsNullOrWhiteSpace(sample.Context) &&
            !TryMapEnum(sample.Context, out context))
        {
            context = ReadingContext.Other;
        }

        var location = MeasurementLocation.Outlet;
        if (!string.IsNullOrWhiteSpace(sample.Location) &&
            !TryMapEnum(sample.Location, out location))
        {
            logger.LogWarning("Unknown measurement location {Location}, using default.", sample.Location);
            location = MeasurementLocation.Outlet;
        }

        MeasurementPhase? phase = null;
        if (!string.IsNullOrWhiteSpace(sample.Phase))
        {
            if (TryMapEnum(sample.Phase, out MeasurementPhase parsedPhase))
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

        return new SampleReading(
            timestamp,
            measurand,
            location,
            context,
            phase,
            value,
            sample.Unit,
            0);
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

    private (TransactionStopReason Reason, string? Raw) MapStopReason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (TransactionStopReason.Local, null);
        }

        if (TryMapEnum<TransactionStopReason>(raw, out var mapped))
        {
            return (mapped, raw);
        }

        logger.LogWarning("Unknown stop reason {Reason}, storing it as Other.", raw);
        return (TransactionStopReason.Other, raw);
    }

    private static bool TryMapEnum<T>(string? value, out T result) where T : struct, Enum
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var compact = value.Trim().Replace(".", string.Empty).Replace("-", string.Empty);
        var name = Enum.GetNames<T>()
            .FirstOrDefault(candidate => string.Equals(candidate, compact, StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return false;
        }

        result = Enum.Parse<T>(name);
        return true;
    }

    private static IEnumerable<DbIdToken> CentralTokens(
        ChargingStation station,
        Transaction transaction,
        DbIdToken? stopToken)
    {
        var tokens = new List<DbIdToken>();
        if (transaction.IdTokenId.HasValue)
        {
            var startToken = station.IdTokens.FirstOrDefault(token => token.Id == transaction.IdTokenId.Value);
            if (startToken?.IdType == DbIdTokenType.Central)
            {
                tokens.Add(startToken);
            }
        }
        if (stopToken?.IdType == DbIdTokenType.Central &&
            tokens.All(token => token.Id != stopToken.Id))
        {
            tokens.Add(stopToken);
        }
        return tokens;
    }

    private static string FormatDecimal(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string BuildStartKey(int connectorId, string idTag, DateTime timestamp, decimal meterStart) =>
        $"{connectorId}|{IdToken.NormalizeToken(idTag)}|{timestamp:O}|{FormatDecimal(meterStart)}";

    private static string BuildStopKey(int transactionId, string? stopToken, DateTime timestamp, decimal meterStop) =>
        $"{transactionId}|{IdToken.NormalizeToken(stopToken ?? string.Empty)}|{timestamp:O}|{FormatDecimal(meterStop)}";

    private sealed record StartWorkResult(
        Transaction Transaction,
        Guid AccountId,
        bool WasNew,
        AuthorizeStatusEnum Status,
        DateTime? ExpiryDate);

    private sealed record StopWorkResult(
        Transaction Transaction,
        Guid AccountId,
        bool WasNewlyEnded,
        AuthorizeStatusEnum? Status,
        DateTime? ExpiryDate,
        DateTime EndedAtUtc);
}
