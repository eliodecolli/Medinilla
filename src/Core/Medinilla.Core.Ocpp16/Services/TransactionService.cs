using System.Globalization;
using System.Text.Json;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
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
    Ocpp16MeterValueMapper meterValueMapper,
    Ocpp16SampleStore sampleStore,
    ConflictRetry conflictRetry) : ITransactionService
{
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
            var timestamp = Ocpp16ValueConversions.ToUtcTimestamp(request.Timestamp);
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

            await FlagSupersededTransactionsAsync(station.Id, request.ConnectorId, timestamp);

            var transaction = new Ocpp16Transaction
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                StartKey = startKey,
                ConnectorId = request.ConnectorId,
                PresentedToken = request.IdTag,
                IdTokenId = token?.Id,
                AuthorizationStatus = status.ToString(),
                StartedAt = timestamp,
                MeterStartWh = request.MeterStart,
                CreatedAt = TimestampPrecision.TruncateToMicroseconds(DateTime.UtcNow),
                Version = 1,
            };
            context.Set<Ocpp16Transaction>().Add(transaction);

            return new StartWorkResult(
                transaction,
                station.AccountId,
                WasNew: true,
                status,
                token?.ExpiryDate);
        });

        if (result.WasNew)
        {
            await EmitLifecycleEventAsync(
                WebhookEventTypes.TransactionStarted,
                clientIdentifier,
                result.AccountId,
                result.Transaction,
                result.Transaction.StartedAt!.Value);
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
            Ocpp16Transaction? linked = null;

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

            var samples = meterValueMapper.MapSamples(station, linked?.Id, request.ConnectorId, request.MeterValue);
            await sampleStore.RecordAsync(station.Id, linked?.Id, samples);
            return 0;
        });

        return new MeterValuesResponse();
    }

    public async Task<StopTransactionResponse> StopTransaction(
        string clientIdentifier,
        StopTransactionRequest request)
    {
        var result = await conflictRetry.RunAsync(async () =>
        {
            var station = await LoadStationAsync(clientIdentifier);
            var timestamp = Ocpp16ValueConversions.ToUtcTimestamp(request.Timestamp);
            var transaction = await FindStoppedTransactionAsync(station.Id, request, timestamp);
            var (stopToken, idTagInfo) = await AuthorizeStopAsync(station, request.IdTag, transaction?.ConnectorId);

            if (transaction is null)
            {
                var (stored, isNew) = await StoreStopForReviewAsync(station, request, timestamp);
                return new StopWorkResult(stored, station.AccountId, isNew, idTagInfo);
            }

            if (transaction.EndedAt is null)
            {
                await EndTransactionAsync(station, transaction, request, timestamp, stopToken);
                return new StopWorkResult(transaction, station.AccountId, WasNewlyEnded: true, idTagInfo);
            }

            FlagConflictingStop(transaction, request.MeterStop, timestamp);
            return new StopWorkResult(transaction, station.AccountId, WasNewlyEnded: false, idTagInfo);
        });

        if (result.WasNewlyEnded)
        {
            LogConsumption(clientIdentifier, result.Transaction);
            await EmitLifecycleEventAsync(
                WebhookEventTypes.TransactionEnded,
                clientIdentifier,
                result.AccountId,
                result.Transaction,
                result.Transaction.EndedAt!.Value);
        }

        return new StopTransactionResponse { IdTagInfo = result.IdTagInfo };
    }

    private async Task<Ocpp16Transaction?> FindStoppedTransactionAsync(
        Guid stationId,
        StopTransactionRequest request,
        DateTime stoppedAt)
    {
        if (request.TransactionId == -1)
        {
            return await FindByStopKeyAsync(stationId, BuildStopKey(request, stoppedAt))
                ?? await FindOnlyOpenTransactionByCardAsync(stationId, request.IdTag, stoppedAt);
        }

        if (request.TransactionId <= 0)
        {
            return null;
        }

        var transaction = await FindByNumberAsync(stationId, request.TransactionId);
        if (transaction is not null && stoppedAt < transaction.StartedAt)
        {
            return null;
        }

        return transaction;
    }

    // A charger sends -1 when it never learned the transaction's number, so the card is all we can match on.
    private async Task<Ocpp16Transaction?> FindOnlyOpenTransactionByCardAsync(
        Guid stationId,
        string? idTag,
        DateTime stoppedAt)
    {
        if (string.IsNullOrWhiteSpace(idTag))
        {
            return null;
        }

        var open = await context.Set<Ocpp16Transaction>()
            .Where(transaction =>
                transaction.ChargingStationId == stationId &&
                transaction.EndedAt == null &&
                transaction.StartedAt <= stoppedAt &&
                transaction.ReviewReason != TransactionReviewReason.SupersededByNewStart)
            .ToListAsync();
        var card = IdToken.NormalizeToken(idTag);
        var sameCard = open
            .Where(transaction => IdToken.NormalizeToken(transaction.PresentedToken ?? string.Empty) == card)
            .ToList();
        return sameCard.Count == 1 ? sameCard[0] : null;
    }

    private async Task<(DbIdToken? Token, IdTagInfo? Info)> AuthorizeStopAsync(
        ChargingStation station,
        string? idTag,
        int? connectorId)
    {
        if (string.IsNullOrWhiteSpace(idTag))
        {
            return (null, null);
        }

        var (token, status) = await AuthorizeTokenAsync(station, idTag, connectorId);
        return (token, BuildIdTagInfo(MapStatus(status), token?.ExpiryDate));
    }

    private async Task EndTransactionAsync(
        ChargingStation station,
        Ocpp16Transaction transaction,
        StopTransactionRequest request,
        DateTime timestamp,
        DbIdToken? stopToken)
    {
        // IdTokenId stays as started: whoever stops a charge must not become the one who pays for it.
        transaction.StopToken = NullIfBlank(request.IdTag);
        transaction.StopKey = request.TransactionId == -1 ? BuildStopKey(request, timestamp) : null;
        transaction.EndedAt = timestamp;
        transaction.MeterStopWh = request.MeterStop;
        (transaction.StopReason, transaction.RawStopReason) = MapStopReason(request.Reason);

        if (request.MeterStop < transaction.MeterStartWh)
        {
            transaction.ReviewReason = TransactionReviewReason.MeterWentBackwards;
        }
        else
        {
            transaction.EnergyWh = request.MeterStop - transaction.MeterStartWh;
            // The real stop answers the doubt raised by a newer start.
            transaction.ReviewReason = null;
        }
        transaction.Version++;

        var samples = meterValueMapper.MapSamples(
            station, transaction.Id, transaction.ConnectorId, request.TransactionData);
        await sampleStore.RecordAsync(station.Id, transaction.Id, samples);

        foreach (var token in station.IdTokens.Where(token =>
                     token.IdType == DbIdTokenType.Central &&
                     (token.Id == transaction.IdTokenId || token.Id == stopToken?.Id)))
        {
            await tokenService.ReleaseCentralToken(token);
        }
    }

    private static void FlagConflictingStop(Ocpp16Transaction transaction, decimal meterStop, DateTime timestamp)
    {
        var isResend = transaction.EndedAt == timestamp && transaction.MeterStopWh == meterStop;
        if (isResend || transaction.ReviewReason == TransactionReviewReason.ConflictingStop)
        {
            return;
        }

        transaction.ReviewReason = TransactionReviewReason.ConflictingStop;
        transaction.Version++;
    }

    private async Task<(Ocpp16Transaction Stored, bool IsNew)> StoreStopForReviewAsync(
        ChargingStation station,
        StopTransactionRequest request,
        DateTime timestamp)
    {
        var stopKey = BuildStopKey(request, timestamp);
        var alreadyStored = await FindByStopKeyAsync(station.Id, stopKey);
        if (alreadyStored is not null)
        {
            return (alreadyStored, false);
        }

        if (request.TransactionId > 0)
        {
            logger.LogWarning(
                "{ClientIdentifier}: StopTransaction referenced unknown transaction {TransactionId}.",
                station.ClientIdentifier,
                request.TransactionId);
        }

        var (stopReason, rawStopReason) = MapStopReason(request.Reason);
        var stored = new Ocpp16Transaction
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            StopKey = stopKey,
            StopToken = NullIfBlank(request.IdTag),
            EndedAt = timestamp,
            MeterStopWh = request.MeterStop,
            StopReason = stopReason,
            RawStopReason = rawStopReason,
            ReviewReason = request.TransactionId == -1
                ? TransactionReviewReason.StopWithoutId
                : TransactionReviewReason.UnknownTransactionId,
            CreatedAt = TimestampPrecision.TruncateToMicroseconds(DateTime.UtcNow),
            Version = 1,
        };
        context.Set<Ocpp16Transaction>().Add(stored);
        return (stored, true);
    }

    private async Task FlagSupersededTransactionsAsync(Guid stationId, int connectorId, DateTime startedAt)
    {
        var superseded = await context.Set<Ocpp16Transaction>()
            .Where(transaction =>
                transaction.ChargingStationId == stationId &&
                transaction.ConnectorId == connectorId &&
                transaction.EndedAt == null &&
                transaction.StartedAt <= startedAt &&
                transaction.ReviewReason != TransactionReviewReason.SupersededByNewStart)
            .ToListAsync();
        foreach (var transaction in superseded)
        {
            transaction.ReviewReason = TransactionReviewReason.SupersededByNewStart;
            transaction.Version++;
        }
    }

    private void LogConsumption(string clientIdentifier, Ocpp16Transaction transaction)
    {
        if (transaction.EnergyWh.HasValue)
        {
            logger.LogInformation(
                "{ci}: StopTransaction: Computed final consumption {cp} Wh for tx={tx}",
                clientIdentifier,
                transaction.EnergyWh,
                transaction.Number);
            return;
        }

        logger.LogWarning(
            "{ci}: StopTransaction: Final consumption is unknown for tx={tx} ({reason})",
            clientIdentifier,
            transaction.Number,
            transaction.ReviewReason?.ToString() ?? "no start reading");
    }

    private async Task EmitLifecycleEventAsync(
        string eventType,
        string clientIdentifier,
        Guid accountId,
        Ocpp16Transaction transaction,
        DateTime timestamp)
    {
        var snapshot = new TransactionLifecycleSnapshot(
            clientIdentifier,
            accountId,
            transaction.Number.ToString(CultureInfo.InvariantCulture),
            transaction.EnergyWh,
            timestamp,
            transaction.ReviewReason?.ToString());
        await eventEmitter.TryEmitAsync(
            eventType,
            DateTimeOffset.UtcNow,
            () => lifecycleEventMapper.Map(snapshot));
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
        ExpiryDate = expiryDate.HasValue ? Ocpp16ValueConversions.ToUtc(expiryDate.Value) : null,
    };

    private Task<Ocpp16Transaction?> FindByStartKeyAsync(Guid stationId, string startKey) =>
        context.Set<Ocpp16Transaction>().FirstOrDefaultAsync(transaction =>
            transaction.ChargingStationId == stationId && transaction.StartKey == startKey);

    private Task<Ocpp16Transaction?> FindByStopKeyAsync(Guid stationId, string stopKey) =>
        context.Set<Ocpp16Transaction>().FirstOrDefaultAsync(transaction =>
            transaction.ChargingStationId == stationId && transaction.StopKey == stopKey);

    // Unmatched stops have a number too, but no charger was ever given it.
    private Task<Ocpp16Transaction?> FindByNumberAsync(Guid stationId, int number) =>
        context.Set<Ocpp16Transaction>().FirstOrDefaultAsync(transaction =>
            transaction.ChargingStationId == stationId &&
            transaction.StartKey != null &&
            transaction.Number == number);

    private (TransactionStopReason Reason, string? Raw) MapStopReason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (TransactionStopReason.Local, null);
        }

        if (Ocpp16ValueConversions.TryMapEnum<TransactionStopReason>(raw, out var mapped))
        {
            return (mapped, raw);
        }

        logger.LogWarning("Unknown stop reason {Reason}, storing it as Other.", raw);
        return (TransactionStopReason.Other, raw);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string FormatDecimal(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string BuildStartKey(int connectorId, string idTag, DateTime timestamp, decimal meterStart) =>
        $"{connectorId}|{IdToken.NormalizeToken(idTag)}|{timestamp:O}|{FormatDecimal(meterStart)}";

    private static string BuildStopKey(StopTransactionRequest request, DateTime timestamp) =>
        $"{request.TransactionId}|{IdToken.NormalizeToken(request.IdTag ?? string.Empty)}|{timestamp:O}|{FormatDecimal(request.MeterStop)}";

    private sealed record StartWorkResult(
        Ocpp16Transaction Transaction,
        Guid AccountId,
        bool WasNew,
        AuthorizeStatusEnum Status,
        DateTime? ExpiryDate);

    private sealed record StopWorkResult(
        Ocpp16Transaction Transaction,
        Guid AccountId,
        bool WasNewlyEnded,
        IdTagInfo? IdTagInfo);
}
