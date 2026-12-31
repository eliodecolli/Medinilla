using System.Text.Json;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using DbIdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;
using SharedTransaction = Medinilla.Core.DataAccess.Relational.Models.Transaction;

namespace Medinilla.Core.Ocpp16.Tests;

public class TransactionActionsShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private static readonly DateTime StartTime = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime EndTime = new(2026, 11, 1, 13, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContext _context;
    private readonly StubAuthorization _authorization = new();
    private readonly Mock<IIdTokenService> _tokenService = new();
    private readonly FakeApplicationEventEmitter _eventEmitter = new();
    private readonly RecordingLogger<TransactionService> _logger = new();
    private readonly RecordingLogger<Ocpp16SampleStore> _sampleLogger = new();
    private readonly AuthorizeAction _authorizeAction;
    private readonly StartTransactionAction _startAction;
    private readonly MeterValuesAction _meterValuesAction;
    private readonly StopTransactionAction _stopAction;

    public TransactionActionsShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _tokenService.Setup(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()))
            .Returns(Task.CompletedTask);
        var service = new TransactionService(
            _logger,
            _context,
            new AuthorizationAlgorithmFactory(
                [_authorization],
                NullLogger<AuthorizationAlgorithmFactory>.Instance),
            _tokenService.Object,
            _eventEmitter,
            new TransactionLifecycleEventMapper(),
            new Ocpp16SampleStore(_context, _sampleLogger),
            new ConflictRetry(_context));
        _authorizeAction = new AuthorizeAction(service, NullLogger<AuthorizeAction>.Instance);
        _startAction = new StartTransactionAction(service, NullLogger<StartTransactionAction>.Instance);
        _meterValuesAction = new MeterValuesAction(service, NullLogger<MeterValuesAction>.Instance);
        _stopAction = new StopTransactionAction(service, NullLogger<StopTransactionAction>.Instance);
    }

    [Theory]
    [InlineData(TokenAuthorizationStatus.Accepted, "Accepted")]
    [InlineData(TokenAuthorizationStatus.Blocked, "Blocked")]
    [InlineData(TokenAuthorizationStatus.Expired, "Expired")]
    [InlineData(TokenAuthorizationStatus.ConcurrentTx, "ConcurrentTx")]
    [InlineData(TokenAuthorizationStatus.Unknown, "Invalid")]
    [InlineData(TokenAuthorizationStatus.Invalid, "Invalid")]
    [InlineData(TokenAuthorizationStatus.NoCredit, "Blocked")]
    [InlineData(TokenAuthorizationStatus.NotAllowedTypeEVSE, "Blocked")]
    [InlineData(TokenAuthorizationStatus.NotAtThisLocation, "Blocked")]
    [InlineData(TokenAuthorizationStatus.NotAtThisTime, "Blocked")]
    public async Task MapEveryAuthorizationStatusToTheOnePointSixEnum(
        TokenAuthorizationStatus status,
        string expected)
    {
        await AddStationAsync();
        _authorization.Status = status;

        var result = await ExecuteAuthorizeAsync("""{"idTag":"TAG"}""");

        Assert.Null(result.Error);
        var root = ResponseSchemaAssertions.AssertMatches("AuthorizeResponse", result.Result!.Payload);
        Assert.Equal(
            expected,
            root.GetProperty("idTagInfo").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ReturnTheTokenExpiryDateAndMatchTheTokenCaseInsensitively()
    {
        var station = await AddStationAsync();
        var expiry = new DateTime(2030, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        var token = await AddTokenAsync(station, "DEADBEEF", expiry: expiry);

        var result = await ExecuteAuthorizeAsync("""{"idTag":"deadbeef"}""");

        Assert.Null(result.Error);
        var root = ResponseSchemaAssertions.AssertMatches("AuthorizeResponse", result.Result!.Payload);
        var info = root.GetProperty("idTagInfo");
        Assert.Equal("Accepted", info.GetProperty("status").GetString());
        Assert.Equal("2030-01-02T15:00:00Z", info.GetProperty("expiryDate").GetString());
        var context = Assert.Single(_authorization.Contexts);
        Assert.Same(token, context.IdToken);
        Assert.Null(context.EvseId);
    }

    [Fact]
    public async Task OmitTheExpiryDateWhenTheTokenHasNone()
    {
        var station = await AddStationAsync();
        await AddTokenAsync(station, "TOKEN1");

        var result = await ExecuteAuthorizeAsync("""{"idTag":"TOKEN1"}""");

        Assert.Null(result.Error);
        var root = ResponseSchemaAssertions.AssertMatches("AuthorizeResponse", result.Result!.Payload);
        Assert.False(root.GetProperty("idTagInfo").TryGetProperty("expiryDate", out _));
    }

    [Theory]
    [InlineData(TokenAuthorizationStatus.Invalid, "Invalid")]
    [InlineData(TokenAuthorizationStatus.Blocked, "Blocked")]
    [InlineData(TokenAuthorizationStatus.Expired, "Expired")]
    [InlineData(TokenAuthorizationStatus.ConcurrentTx, "ConcurrentTx")]
    public async Task AlwaysStoreAndReturnAnIdForEveryAuthorizationStatus(
        TokenAuthorizationStatus status,
        string expectedStatus)
    {
        var station = await AddStationAsync();
        _authorization.Status = status;

        var result = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));

        Assert.Null(result.Error);
        var root = ResponseSchemaAssertions.AssertMatches("StartTransactionResponse", result.Result!.Payload);
        Assert.Equal(expectedStatus, root.GetProperty("idTagInfo").GetProperty("status").GetString());
        var transactionId = root.GetProperty("transactionId").GetInt32();
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.True(transactionId > 0, $"response={transactionId}, stored={stored.Number}");
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(expectedStatus, stored.AuthorizationStatus);
        Assert.Equal("TAG", stored.PresentedToken);
        Assert.Equal(1, stored.ConnectorId);
        Assert.Equal(StartTime, stored.StartedAt);
        Assert.Equal(100m, stored.MeterStartWh);
        var webhook = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionStarted);
        var payload = Assert.IsType<TransactionLifecycleEvent>(webhook.Payload);
        Assert.Equal(transactionId.ToString(), payload.TransactionId);
        Assert.False(payload.HasConsumptionWh);
    }

    [Fact]
    public async Task ReturnTheStoredIdAndStatusOnARetryWithADifferentMessageId()
    {
        var station = await AddStationAsync();
        var expiry = new DateTime(2030, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        var token = await AddTokenAsync(station, "TOKEN1", expiry: expiry);
        var first = await ExecuteStartAsync(
            StartPayload(1, "token1", 123.0m, StartTime),
            messageId: "message-1");
        var firstResponse = ReadResponse<StartTransactionResponse>(first);
        var firstId = firstResponse.TransactionId;
        Assert.Equal(expiry, firstResponse.IdTagInfo.ExpiryDate);

        token.Blocked = true;
        _authorization.Status = TokenAuthorizationStatus.Blocked;
        await _context.SaveChangesAsync();

        var second = await ExecuteStartAsync(
            """{"connectorId":1,"idTag":"TOKEN1","meterStart":123,"timestamp":"2026-11-01T12:00:00Z"}""",
            messageId: "message-2");

        Assert.Null(second.Error);
        ResponseSchemaAssertions.AssertMatches("StartTransactionResponse", second.Result!.Payload);
        var secondResponse = ReadResponse<StartTransactionResponse>(second);
        Assert.Equal(firstId, secondResponse.TransactionId);
        Assert.Equal(AuthorizeStatusEnum.Accepted, secondResponse.IdTagInfo.Status);
        Assert.Equal(expiry, secondResponse.IdTagInfo.ExpiryDate);
        Assert.Equal(1, (await TransactionsAsync(station.Id)).Count);
        Assert.Single(_authorization.Contexts);
        Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionStarted);
    }

    [Theory]
    [InlineData("connector")]
    [InlineData("timestamp")]
    [InlineData("meterStart")]
    [InlineData("idTag")]
    public async Task CreateANewTransactionWhenAnyStartKeyComponentDiffers(string changedComponent)
    {
        var station = await AddStationAsync();
        var first = await ExecuteStartAsync(StartPayload(1, "TAG-A", 100m, StartTime));
        var firstId = ReadResponse<StartTransactionResponse>(first).TransactionId;

        var connector = changedComponent == "connector" ? 2 : 1;
        var idTag = changedComponent == "idTag" ? "TAG-B" : "TAG-A";
        var meterStart = changedComponent == "meterStart" ? 101m : 100m;
        var timestamp = changedComponent == "timestamp" ? StartTime.AddMinutes(1) : StartTime;
        var second = await ExecuteStartAsync(StartPayload(connector, idTag, meterStart, timestamp));

        Assert.Null(second.Error);
        var secondId = ReadResponse<StartTransactionResponse>(second).TransactionId;
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(2, (await TransactionsAsync(station.Id)).Count);
        Assert.Equal(2, _eventEmitter.Events.Count(e =>
            e.EventType == WebhookEventTypes.TransactionStarted));
    }

    [Fact]
    public async Task SupersedeAnOlderOpenTransactionOnTheSameConnector()
    {
        var station = await AddStationAsync();
        await ExecuteStartAsync(StartPayload(1, "TAG-A", 100m, StartTime));
        await ExecuteStartAsync(StartPayload(2, "TAG-B", 100m, StartTime));

        var result = await ExecuteStartAsync(StartPayload(1, "TAG-C", 100m, StartTime.AddMinutes(5)));

        Assert.Null(result.Error);
        var transactions = await TransactionsAsync(station.Id);
        var newer = Assert.Single(transactions, t => t.PresentedToken == "TAG-C");
        Assert.Null(newer.ReviewReason);
        var olderSameConnector = Assert.Single(transactions, t => t.PresentedToken == "TAG-A");
        Assert.Equal(TransactionReviewReason.SupersededByNewStart, olderSameConnector.ReviewReason);
        var otherConnector = Assert.Single(transactions, t => t.PresentedToken == "TAG-B");
        Assert.Null(otherConnector.ReviewReason);
    }

    [Fact]
    public async Task CheckEvseRestrictionsAgainstTheConnectorAndStoreNoEvse()
    {
        var station = await AddStationAsync();
        await AddTokenAsync(station, "TOKEN1");
        int? capturedConnector = null;
        _authorization.Handler = context =>
        {
            capturedConnector = context.EvseId;
            return TokenAuthorizationStatus.NotAllowedTypeEVSE;
        };

        var result = await ExecuteStartAsync(StartPayload(3, "TOKEN1", 100m, StartTime));

        Assert.Null(result.Error);
        var response = ReadResponse<StartTransactionResponse>(result);
        Assert.Equal(AuthorizeStatusEnum.Blocked, response.IdTagInfo.Status);
        Assert.Equal(3, capturedConnector);
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(3, stored.ConnectorId);
        Assert.Equal("Blocked", stored.AuthorizationStatus);
    }

    [Fact]
    public async Task LinkKnownMeterValuesBothBeforeAndAfterTheStopAndConfirmTheId()
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.False(stored.IdConfirmed);

        var beforeStop = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            transactionId,
            Meter(StartTime.AddMinutes(1), Sample("120"))));
        Assert.Null(beforeStop.Error);
        ResponseSchemaAssertions.AssertMatches("MeterValuesResponse", beforeStop.Result!.Payload);
        stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.True(stored.IdConfirmed);

        var stop = await ExecuteStopAsync(StopPayload(transactionId, 150m, EndTime));
        Assert.Null(stop.Error);
        var afterStop = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            transactionId,
            Meter(EndTime.AddMinutes(1), Sample("150"))));
        Assert.Null(afterStop.Error);

        var samples = await SamplesAsync(station.Id);
        Assert.Equal(2, samples.Count);
        Assert.All(samples, sample => Assert.Equal(stored.Id, sample.TransactionId));
    }

    [Fact]
    public async Task TreatAnIdOfAnotherChargerAsUnknownAndLogIt()
    {
        var station = await AddStationAsync();
        var otherStation = await AddStationAsync("station-2");
        var otherStart = await ExecuteStartAsync(
            StartPayload(1, "TAG", 100m, StartTime),
            clientIdentifier: "station-2");
        var otherNumber = ReadResponse<StartTransactionResponse>(otherStart).TransactionId;

        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            otherNumber,
            Meter(StartTime.AddMinutes(1), Sample("120"))));

        Assert.Null(result.Error);
        ResponseSchemaAssertions.AssertMatches("MeterValuesResponse", result.Result!.Payload);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Null(sample.TransactionId);
        Assert.Contains(_logger.Entries, entry =>
            entry.Level == LogLevel.Warning && entry.Message.Contains("unknown transaction"));
        var otherTransaction = Assert.Single(await TransactionsAsync(otherStation.Id));
        Assert.Null(otherTransaction.EndedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task StoreMeterValuesWithoutTransactionWhenTheIdIsAbsentOrZero(int? transactionId)
    {
        var station = await AddStationAsync();
        await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));

        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            transactionId,
            Meter(StartTime.AddMinutes(1), Sample("120"))));

        Assert.Null(result.Error);
        ResponseSchemaAssertions.AssertMatches("MeterValuesResponse", result.Result!.Payload);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Null(sample.TransactionId);
        Assert.DoesNotContain(_logger.Entries, entry => entry.Message.Contains("unknown transaction"));
    }

    [Fact]
    public async Task LinkMinusOneMeterValuesToTheSingleFittingOpenTransaction()
    {
        var station = await AddStationAsync();
        var fitting = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime.AddMinutes(-10));
        await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime.AddMinutes(-9), idConfirmed: true);
        await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime.AddMinutes(-8),
            reviewReason: TransactionReviewReason.SupersededByNewStart);
        await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime.AddMinutes(10));
        await AddTransactionAsync(station, "TAG", connectorId: 2,
            startedAt: StartTime.AddMinutes(-7));

        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            -1,
            Meter(StartTime, Sample("120"))));

        Assert.Null(result.Error);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(fitting.Id, sample.TransactionId);
        var storedFitting = await _context.Set<Ocpp16Transaction>().AsNoTracking()
            .SingleAsync(t => t.Id == fitting.Id);
        Assert.False(storedFitting.IdConfirmed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task StoreMinusOneMeterValuesWithoutTransactionWhenNotExactlyOneFits(int candidateCount)
    {
        var station = await AddStationAsync();
        for (var i = 0; i < candidateCount; i++)
        {
            await AddTransactionAsync(station, "TAG", connectorId: 1,
                startedAt: StartTime.AddMinutes(-10 - i));
        }

        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            -1,
            Meter(StartTime, Sample("120"))));

        Assert.Null(result.Error);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Null(sample.TransactionId);
        var transactions = await TransactionsAsync(station.Id);
        Assert.All(transactions, transaction => Assert.False(transaction.IdConfirmed));
    }

    [Fact]
    public async Task ApplyTheAccountAllowedMeasurands()
    {
        var station = await AddStationAsync(allowedMeasurands: nameof(Measurand.Voltage));
        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            null,
            Meter(StartTime,
                Sample("230", measurand: "Voltage", unit: "V"),
                Sample("100", measurand: "Energy.Active.Import.Register", unit: "Wh"))));

        Assert.Null(result.Error);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(Measurand.Voltage, sample.Measurand);
        Assert.Equal(230m, sample.Value);
    }

    [Fact]
    public async Task SkipUnreadableReadingsAndStoreTheRest()
    {
        var station = await AddStationAsync();
        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            null,
            Meter(StartTime,
                Sample("230", "Voltage", "Sample.Clock", "Inlet", "L1-N", "V"),
                Sample("999", "Voltage", format: "SignedData"),
                Sample("not-a-number", "Voltage"),
                Sample("9999999999999999999999999999999999999999", "Voltage"),
                Sample("5", "Not.A.Measurand"))));

        Assert.Null(result.Error);
        ResponseSchemaAssertions.AssertMatches("MeterValuesResponse", result.Result!.Payload);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(230m, sample.Value);
        Assert.Equal(Measurand.Voltage, sample.Measurand);
        Assert.Equal(ReadingContext.SampleClock, sample.Context);
        Assert.Equal(MeasurementLocation.Inlet, sample.Location);
        Assert.Equal(MeasurementPhase.L1N, sample.Phase);
        Assert.Equal("V", sample.Unit);
        Assert.True(_logger.Entries.Count(entry => entry.Level == LogLevel.Warning) >= 4);
    }

    [Fact]
    public async Task StoreEachMeterReadingOnceWhenRetriedWithADifferentMessageId()
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;
        var payload = MeterValuesPayload(
            1,
            transactionId,
            Meter(StartTime.AddMinutes(1), Sample("120")));

        var first = await ExecuteMeterValuesAsync(payload, "message-1");
        var second = await ExecuteMeterValuesAsync(payload, "message-2");

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Single(await SamplesAsync(station.Id));
    }

    [Fact]
    public async Task KeepTheFirstReadingAndLogAWarningWhenARepeatedValueDiffers()
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;
        var reading = Meter(StartTime.AddMinutes(1), Sample("100"));

        await ExecuteMeterValuesAsync(MeterValuesPayload(1, transactionId, reading), "message-1");
        await ExecuteMeterValuesAsync(MeterValuesPayload(1, transactionId, reading), "message-2");
        await ExecuteMeterValuesAsync(
            MeterValuesPayload(1, transactionId, Meter(StartTime.AddMinutes(1), Sample("200"))),
            "message-3");

        var stored = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(100m, stored.Value);
        Assert.Single(_sampleLogger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task SkipDuplicateReadingsWithinTheSameMessage()
    {
        var station = await AddStationAsync();

        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            null,
            Meter(StartTime, Sample("100"), Sample("200"), Sample("100"))));

        Assert.Null(result.Error);
        var stored = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(100m, stored.Value);
        Assert.Single(_sampleLogger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TruncateStoredTimestampsToMicroseconds()
    {
        var station = await AddStationAsync();
        var timestampWithSubMicrosecondTicks = StartTime.AddTicks(7);
        var start = await ExecuteStartAsync(
            StartPayload(1, "TAG", 100m, timestampWithSubMicrosecondTicks));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;

        await ExecuteMeterValuesAsync(MeterValuesPayload(
            1,
            transactionId,
            Meter(timestampWithSubMicrosecondTicks, Sample("100"))));

        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(StartTime, stored.StartedAt);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(StartTime, sample.Timestamp);
        Assert.Equal(0, sample.Timestamp.Ticks % TimeSpan.TicksPerMicrosecond);
    }

    [Fact]
    public async Task EndAKnownOpenTransactionStoreDataAndReleaseTheCentralToken()
    {
        var station = await AddStationAsync();
        var token = await AddTokenAsync(
            station,
            "TOKEN1",
            DbIdTokenType.Central,
            new DateTime(2030, 1, 2, 15, 0, 0, DateTimeKind.Utc));
        var start = await ExecuteStartAsync(StartPayload(1, "TOKEN1", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;

        var stop = await ExecuteStopAsync(StopPayload(
            transactionId,
            150m,
            EndTime,
            idTag: "token1",
            reason: "Remote",
            transactionData:
            [
                Meter(EndTime,
                    Sample("150", context: "Transaction.End"),
                    Sample("999", context: "Transaction.End", format: "SignedData")),
            ]));

        Assert.Null(stop.Error);
        var root = ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", stop.Result!.Payload);
        Assert.Equal("Accepted", root.GetProperty("idTagInfo").GetProperty("status").GetString());
        Assert.Equal("2030-01-02T15:00:00Z", root.GetProperty("idTagInfo").GetProperty("expiryDate").GetString());
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(EndTime, stored.EndedAt);
        Assert.Equal(150m, stored.MeterStopWh);
        Assert.Equal(50m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Remote, stored.StopReason);
        Assert.Equal("Remote", stored.RawStopReason);
        Assert.Equal("token1", stored.StopToken);
        Assert.True(stored.IdConfirmed);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(stored.Id, sample.TransactionId);
        _tokenService.Verify(s => s.ReleaseCentralToken(token), Times.Once);
        var ended = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        var payload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
        Assert.Equal(transactionId.ToString(), payload.TransactionId);
        Assert.True(payload.HasConsumptionWh);
        Assert.Equal(50d, payload.ConsumptionWh);
        Assert.Equal(string.Empty, payload.ReviewReason);
    }

    [Fact]
    public async Task DefaultToLocalStopReasonAndOmitIdTagInfoWhenTheMessageHasNoIdTag()
    {
        var station = await AddStationAsync();
        var token = await AddTokenAsync(station, "TOKEN1", DbIdTokenType.ISO14443);
        var start = await ExecuteStartAsync(StartPayload(1, "TOKEN1", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;

        var stop = await ExecuteStopAsync(StopPayload(transactionId, 150m, EndTime));

        Assert.Null(stop.Error);
        ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", stop.Result!.Payload);
        Assert.Equal("{}", stop.Result!.Payload);
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(TransactionStopReason.Local, stored.StopReason);
        Assert.Null(stored.RawStopReason);
        Assert.Null(stored.StopToken);
        Assert.Equal(50m, stored.EnergyWh);
        Assert.True(stored.IdConfirmed);
        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.False(token.Blocked);
        var ended = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        var payload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
        Assert.True(payload.HasConsumptionWh);
        Assert.Equal(50d, payload.ConsumptionWh);
    }

    [Fact]
    public async Task MapAnUnknownStopReasonToOtherAndKeepTheRawText()
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;

        await ExecuteStopAsync(StopPayload(transactionId, 150m, EndTime, reason: "Weather"));

        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(TransactionStopReason.Other, stored.StopReason);
        Assert.Equal("Weather", stored.RawStopReason);
    }

    [Fact]
    public async Task KeepEnergyNullAndFlagMeterWentBackwards()
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;

        var stop = await ExecuteStopAsync(StopPayload(transactionId, 90m, EndTime));

        Assert.Null(stop.Error);
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Null(stored.EnergyWh);
        Assert.Equal(90m, stored.MeterStopWh);
        Assert.Equal(TransactionReviewReason.MeterWentBackwards, stored.ReviewReason);
        var ended = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        var payload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
        Assert.False(payload.HasConsumptionWh);
        Assert.Equal("MeterWentBackwards", payload.ReviewReason);
        Assert.Single(_logger.Entries, entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.Contains($"consumption is unknown for tx={transactionId} (MeterWentBackwards)"));
    }

    [Fact]
    public async Task ChangeNothingWhenTheSameEndedStopArrivesAgain()
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;
        await ExecuteStopAsync(StopPayload(transactionId, 150m, EndTime), messageId: "message-1");
        var afterFirst = Assert.Single(await TransactionsAsync(station.Id));

        var retry = await ExecuteStopAsync(
            StopPayload(transactionId, 150m, EndTime, reason: "Remote"),
            messageId: "message-2");

        Assert.Null(retry.Error);
        ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", retry.Result!.Payload);
        var afterRetry = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(afterFirst.Version, afterRetry.Version);
        Assert.Equal(EndTime, afterRetry.EndedAt);
        Assert.Equal(150m, afterRetry.MeterStopWh);
        Assert.Equal(50m, afterRetry.EnergyWh);
        Assert.Equal(TransactionStopReason.Local, afterRetry.StopReason);
        Assert.Null(afterRetry.ReviewReason);
        Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        Assert.Single(_logger.Entries, entry =>
            entry.Level == LogLevel.Information &&
            entry.Message.Contains($"final consumption 50 Wh for tx={transactionId}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepTheFirstEndAndFlagConflictingStop(bool changeTime)
    {
        var station = await AddStationAsync();
        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var transactionId = ReadResponse<StartTransactionResponse>(start).TransactionId;
        await ExecuteStopAsync(StopPayload(transactionId, 150m, EndTime));

        var second = await ExecuteStopAsync(StopPayload(
            transactionId,
            changeTime ? 150m : 160m,
            changeTime ? EndTime.AddMinutes(5) : EndTime));

        Assert.Null(second.Error);
        ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", second.Result!.Payload);
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(EndTime, stored.EndedAt);
        Assert.Equal(150m, stored.MeterStopWh);
        Assert.Equal(50m, stored.EnergyWh);
        Assert.Equal(TransactionReviewReason.ConflictingStop, stored.ReviewReason);
        Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task StoreAnUnknownStopOnceAsUnmatchedAndEmitEndedWithReviewReason()
    {
        var station = await AddStationAsync();
        var otherStation = await AddStationAsync("station-2");
        var otherStart = await ExecuteStartAsync(
            StartPayload(1, "TAG", 100m, StartTime),
            clientIdentifier: "station-2");
        var otherNumber = ReadResponse<StartTransactionResponse>(otherStart).TransactionId;
        var payload = StopPayload(
            otherNumber,
            200m,
            EndTime,
            idTag: "UNKNOWN",
            reason: "PowerLoss");

        var first = await ExecuteStopAsync(payload, messageId: "message-1");

        Assert.Null(first.Error);
        var root = ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", first.Result!.Payload);
        Assert.Equal("Invalid", root.GetProperty("idTagInfo").GetProperty("status").GetString());
        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.True(stored.Number > 0);
        Assert.Null(stored.StartedAt);
        Assert.Null(stored.MeterStartWh);
        Assert.Null(stored.ConnectorId);
        Assert.Equal(EndTime, stored.EndedAt);
        Assert.Equal(200m, stored.MeterStopWh);
        Assert.Null(stored.EnergyWh);
        Assert.Equal(TransactionStopReason.PowerLoss, stored.StopReason);
        Assert.Equal("PowerLoss", stored.RawStopReason);
        Assert.Equal("UNKNOWN", stored.StopToken);
        Assert.Equal(TransactionReviewReason.UnknownTransactionId, stored.ReviewReason);
        Assert.NotNull(stored.StopKey);
        Assert.False(stored.IdConfirmed);
        var ended = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        var webhookPayload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
        Assert.Equal(stored.Number.ToString(), webhookPayload.TransactionId);
        Assert.False(webhookPayload.HasConsumptionWh);
        Assert.Equal("UnknownTransactionId", webhookPayload.ReviewReason);
        var otherTransaction = Assert.Single(await TransactionsAsync(otherStation.Id));
        Assert.Null(otherTransaction.EndedAt);

        var retry = await ExecuteStopAsync(payload, messageId: "message-2");

        Assert.Null(retry.Error);
        var afterRetry = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(stored.Version, afterRetry.Version);
        Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task MergeMinusOneWhenTheIdTagMatchesExactlyOneCandidate()
    {
        var station = await AddStationAsync();
        await AddTokenAsync(station, "TAG-A");
        await AddTokenAsync(station, "TAG-B");
        var candidate = await AddTransactionAsync(station, "TAG-A", connectorId: 1,
            startedAt: StartTime.AddMinutes(-10), meterStart: 100m);
        var other = await AddTransactionAsync(station, "TAG-B", connectorId: 2,
            startedAt: StartTime.AddMinutes(-5), meterStart: 50m);

        var result = await ExecuteStopAsync(StopPayload(
            -1,
            200m,
            EndTime,
            idTag: "tag-a",
            reason: "EVDisconnected"));

        Assert.Null(result.Error);
        var root = ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", result.Result!.Payload);
        Assert.Equal("Accepted", root.GetProperty("idTagInfo").GetProperty("status").GetString());
        var storedCandidate = await _context.Set<Ocpp16Transaction>().AsNoTracking()
            .SingleAsync(t => t.Id == candidate.Id);
        Assert.Equal(EndTime, storedCandidate.EndedAt);
        Assert.Equal(100m, storedCandidate.EnergyWh);
        Assert.Equal("tag-a", storedCandidate.StopToken);
        Assert.Equal(TransactionStopReason.EVDisconnected, storedCandidate.StopReason);
        Assert.False(storedCandidate.IdConfirmed);
        var storedOther = await _context.Set<Ocpp16Transaction>().AsNoTracking()
            .SingleAsync(t => t.Id == other.Id);
        Assert.Null(storedOther.EndedAt);
        var stationTransactions = await TransactionsAsync(station.Id);
        Assert.Equal(2, stationTransactions.Count);
        Assert.DoesNotContain(stationTransactions, t => t.ReviewReason == TransactionReviewReason.StopWithoutId);
        var ended = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        Assert.Equal(
            candidate.Number.ToString(),
            Assert.IsType<TransactionLifecycleEvent>(ended.Payload).TransactionId);
    }

    [Fact]
    public async Task ChangeNothingWhenAMergedMinusOneStopIsRepeated()
    {
        var station = await AddStationAsync();
        await AddTransactionAsync(station, "TAG");
        // Another open charge with the same card: the repeat must not end this one either.
        await AddTransactionAsync(station, "TAG", connectorId: 2, meterStart: 900m);
        var payload = StopPayload(-1, 200m, EndTime, idTag: "TAG");

        await ExecuteStopAsync(payload, messageId: "message-1");
        var before = await TransactionsAsync(station.Id);
        var retry = await ExecuteStopAsync(payload, messageId: "message-2");

        Assert.Null(retry.Error);
        var after = await TransactionsAsync(station.Id);
        Assert.Equal(2, after.Count);
        Assert.Equal(before.Select(t => (t.EndedAt, t.Version)), after.Select(t => (t.EndedAt, t.Version)));
        Assert.Single(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task MergeAMinusOneStopAfterMinusOneMeterValues()
    {
        var station = await AddStationAsync();
        var transaction = await AddTransactionAsync(station, "TAG");

        await ExecuteMeterValuesAsync(MeterValuesPayload(1, -1, Meter(StartTime.AddMinutes(5), Sample("120"))));
        await ExecuteMeterValuesAsync(MeterValuesPayload(1, -1, Meter(StartTime.AddMinutes(10), Sample("140"))));
        await ExecuteStopAsync(StopPayload(-1, 200m, EndTime, idTag: "TAG"));

        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(EndTime, stored.EndedAt);
        Assert.Equal(100m, stored.EnergyWh);
        Assert.All(await SamplesAsync(station.Id), sample => Assert.Equal(transaction.Id, sample.TransactionId));
    }

    [Fact]
    public async Task NotAttributeTheChargeToTheTokenThatStoppedIt()
    {
        var station = await AddStationAsync();
        await AddTokenAsync(station, "STOPPER");
        var start = ReadResponse<StartTransactionResponse>(
            await ExecuteStartAsync(StartPayload(1, "STRANGER", 100m, StartTime)));

        await ExecuteStopAsync(StopPayload(start.TransactionId, 200m, EndTime, idTag: "STOPPER"));

        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal("STOPPER", stored.StopToken);
        Assert.Null(stored.IdTokenId);
    }

    [Fact]
    public async Task StoreTheChargeWhenTheAuthorizationSettingsAreBroken()
    {
        var station = await AddStationAsync();
        _authorization.Handler = _ => throw new OcppAuthorizationException("no settings");

        var start = await ExecuteStartAsync(StartPayload(1, "TAG", 100m, StartTime));
        var response = ReadResponse<StartTransactionResponse>(start);
        var stop = await ExecuteStopAsync(StopPayload(response.TransactionId, 200m, EndTime, idTag: "TAG"));

        Assert.Equal(AuthorizeStatusEnum.Invalid, response.IdTagInfo.Status);
        Assert.Null(stop.Error);
        Assert.Equal(100m, Assert.Single(await TransactionsAsync(station.Id)).EnergyWh);
    }

    [Theory]
    [InlineData(TransactionReviewReason.SupersededByNewStart)]
    [InlineData(TransactionReviewReason.PossibleMissedStop)]
    public async Task ClearTheDoubtWhenTheRealStopArrives(TransactionReviewReason reason)
    {
        var station = await AddStationAsync();
        var transaction = await AddTransactionAsync(station, "TAG", reviewReason: reason);

        await ExecuteStopAsync(StopPayload(transaction.Number, 200m, EndTime));

        var stored = Assert.Single(await TransactionsAsync(station.Id));
        Assert.Equal(EndTime, stored.EndedAt);
        Assert.Null(stored.ReviewReason);
    }

    [Fact]
    public async Task NotLetAnUnmatchedStopPassForATransactionTheChargerWasGiven()
    {
        var station = await AddStationAsync();
        await ExecuteStopAsync(StopPayload(987654, 200m, EndTime));
        var unmatched = Assert.Single(await TransactionsAsync(station.Id));

        await ExecuteStopAsync(StopPayload(unmatched.Number, 300m, EndTime.AddHours(1)));

        var stored = await TransactionsAsync(station.Id);
        Assert.Equal(2, stored.Count);
        Assert.All(stored, t => Assert.Equal(TransactionReviewReason.UnknownTransactionId, t.ReviewReason));
    }

    [Fact]
    public async Task SkipReadingsThatWouldOverflowOrPassForATotal()
    {
        var station = await AddStationAsync();

        var result = await ExecuteMeterValuesAsync(MeterValuesPayload(1, null, Meter(
            StartTime,
            Sample("70000000000000000000000000000", unit: "kWh"),
            Sample("5", phase: "L9"),
            Sample("7", context: "Something.New"))));

        Assert.Null(result.Error);
        var sample = Assert.Single(await SamplesAsync(station.Id));
        Assert.Equal(7m, sample.Value);
        Assert.Equal(ReadingContext.Other, sample.Context);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("OTHER")]
    public async Task StoreMinusOneWithoutTransactionAndFlagPossibleMissedStopWhenIdTagDoesNotMatch(
        string? idTag)
    {
        var station = await AddStationAsync();
        var candidate = await AddTransactionAsync(station, "TAG-A", connectorId: 1,
            startedAt: StartTime.AddMinutes(-10), meterStart: 100m);
        var payload = StopPayload(-1, 200m, EndTime, idTag: idTag);

        var result = await ExecuteStopAsync(payload, messageId: "message-1");

        Assert.Null(result.Error);
        var root = ResponseSchemaAssertions.AssertMatches("StopTransactionResponse", result.Result!.Payload);
        if (idTag is null)
        {
            Assert.Equal("{}", result.Result!.Payload);
        }
        else
        {
            Assert.Equal("Invalid", root.GetProperty("idTagInfo").GetProperty("status").GetString());
        }
        var transactions = await TransactionsAsync(station.Id);
        var storedCandidate = Assert.Single(transactions, t => t.Id == candidate.Id);
        Assert.Null(storedCandidate.EndedAt);
        Assert.Equal(TransactionReviewReason.PossibleMissedStop, storedCandidate.ReviewReason);
        var unmatched = Assert.Single(transactions, t => t.Id != candidate.Id);
        Assert.Equal(TransactionReviewReason.StopWithoutId, unmatched.ReviewReason);
        Assert.Null(unmatched.StartedAt);
        Assert.Null(unmatched.EnergyWh);
        Assert.Equal(EndTime, unmatched.EndedAt);
        Assert.Equal(200m, unmatched.MeterStopWh);
        Assert.Equal(idTag, unmatched.StopToken);
        Assert.NotNull(unmatched.StopKey);
        var ended = Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
        var webhookPayload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
        Assert.Equal(unmatched.Number.ToString(), webhookPayload.TransactionId);
        Assert.False(webhookPayload.HasConsumptionWh);
        Assert.Equal("StopWithoutId", webhookPayload.ReviewReason);

        var retry = await ExecuteStopAsync(payload, messageId: "message-2");

        Assert.Null(retry.Error);
        Assert.Equal(2, (await TransactionsAsync(station.Id)).Count);
        Assert.Single(_eventEmitter.Events,
            e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task StoreMinusOneAsStopWithoutIdWhenSeveralCandidatesMatchTheIdTag()
    {
        var station = await AddStationAsync();
        var first = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime.AddMinutes(-10), meterStart: 100m);
        var second = await AddTransactionAsync(station, "TAG", connectorId: 2,
            startedAt: StartTime.AddMinutes(-9), meterStart: 100m);

        var result = await ExecuteStopAsync(StopPayload(-1, 200m, EndTime, idTag: "TAG"));

        Assert.Null(result.Error);
        var transactions = await TransactionsAsync(station.Id);
        var unmatched = Assert.Single(transactions, t => t.ReviewReason == TransactionReviewReason.StopWithoutId);
        Assert.Null(unmatched.StartedAt);
        var storedFirst = Assert.Single(transactions, t => t.Id == first.Id);
        var storedSecond = Assert.Single(transactions, t => t.Id == second.Id);
        Assert.Null(storedFirst.EndedAt);
        Assert.Null(storedSecond.EndedAt);
        Assert.Null(storedFirst.ReviewReason);
        Assert.Null(storedSecond.ReviewReason);
    }

    [Fact]
    public async Task MergeMinusOneOnlyWithCandidatesFittingEveryRule()
    {
        var station = await AddStationAsync();
        var otherStation = await AddStationAsync("station-2");
        var valid = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime, meterStart: 100m);
        var wrongProtocol = await AddSharedTransactionAsync(station, "TAG", OcppProtocols.Ocpp201, connectorId: 1,
            startedAt: StartTime, meterStart: 100m);
        var confirmed = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime, meterStart: 100m, idConfirmed: true);
        var superseded = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime, meterStart: 100m,
            reviewReason: TransactionReviewReason.SupersededByNewStart);
        var startedLate = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: EndTime.AddMinutes(1), meterStart: 100m);
        var meterStartTooHigh = await AddTransactionAsync(station, "TAG", connectorId: 1,
            startedAt: StartTime, meterStart: 300m);
        var otherCharger = await AddTransactionAsync(otherStation, "TAG", connectorId: 1,
            startedAt: StartTime, meterStart: 100m);

        var result = await ExecuteStopAsync(StopPayload(-1, 200m, EndTime, idTag: "TAG"));

        Assert.Null(result.Error);
        var storedValid = await _context.Set<Ocpp16Transaction>().AsNoTracking()
            .SingleAsync(t => t.Id == valid.Id);
        Assert.Equal(EndTime, storedValid.EndedAt);
        Assert.Equal(100m, storedValid.EnergyWh);
        var storedShared = await _context.Set<SharedTransaction>().AsNoTracking()
            .SingleAsync(t => t.Id == wrongProtocol.Id);
        Assert.Null(storedShared.EndedAt);
        foreach (var excludedId in new[]
                 {
                     confirmed.Id, superseded.Id,
                     startedLate.Id, meterStartTooHigh.Id, otherCharger.Id,
                 })
        {
            var excluded = await _context.Set<Ocpp16Transaction>().AsNoTracking()
                .SingleAsync(t => t.Id == excludedId);
            Assert.Null(excluded.EndedAt);
        }
        var stationTransactions = await TransactionsAsync(station.Id);
        Assert.Equal(5, stationTransactions.Count);
        Assert.DoesNotContain(stationTransactions,
            t => t.ReviewReason == TransactionReviewReason.StopWithoutId);
    }

    [Theory]
    [InlineData(OcppActionNames.Authorize, "{}")]
    [InlineData(OcppActionNames.StartTransaction,
        """{"connectorId":1,"idTag":"TAG","timestamp":"2026-11-01T12:00:00Z"}""")]
    [InlineData(OcppActionNames.MeterValues, """{"connectorId":1}""")]
    [InlineData(OcppActionNames.StopTransaction,
        """{"transactionId":1,"timestamp":"2026-11-01T12:00:00Z"}""")]
    public async Task ThrowTheFormatErrorWhenARequiredFieldIsMissing(
        string actionName,
        string payload)
    {
        var action = ActionFor(actionName);

        await Assert.ThrowsAsync<InvalidOcppPayloadException>(
            () => action.Execute(CreateCall(actionName, payload), ClientIdentifier));

        Assert.Empty(_authorization.Contexts);
    }

    [Fact]
    public async Task ReturnInternalErrorWhenTheDatabaseFailsOnEveryAction()
    {
        var results = new[]
        {
            await ExecuteAuthorizeAsync("""{"idTag":"TAG"}""", clientIdentifier: "missing-station"),
            await ExecuteStartAsync(
                StartPayload(1, "TAG", 100m, StartTime),
                clientIdentifier: "missing-station"),
            await ExecuteMeterValuesAsync(
                MeterValuesPayload(1, null, Meter(StartTime, Sample("1"))),
                clientIdentifier: "missing-station"),
            await ExecuteStopAsync(
                StopPayload(1, 100m, EndTime),
                clientIdentifier: "missing-station"),
        };

        foreach (var result in results)
        {
            Assert.Null(result.Result);
            Assert.NotNull(result.Error);
            Assert.Equal(OcppCallError.ErrorCodes.InternalError, result.Error.ErrorCode);
        }
    }

    private IOcppAction ActionFor(string actionName) => actionName switch
    {
        OcppActionNames.Authorize => _authorizeAction,
        OcppActionNames.StartTransaction => _startAction,
        OcppActionNames.MeterValues => _meterValuesAction,
        OcppActionNames.StopTransaction => _stopAction,
        _ => throw new ArgumentOutOfRangeException(nameof(actionName)),
    };

    private Task<RpcResult> ExecuteAuthorizeAsync(
        string payload,
        string messageId = "message-1",
        string clientIdentifier = ClientIdentifier) =>
        _authorizeAction.Execute(
            CreateCall(OcppActionNames.Authorize, payload, messageId),
            clientIdentifier);

    private Task<RpcResult> ExecuteStartAsync(
        string payload,
        string messageId = "message-1",
        string clientIdentifier = ClientIdentifier) =>
        _startAction.Execute(
            CreateCall(OcppActionNames.StartTransaction, payload, messageId),
            clientIdentifier);

    private Task<RpcResult> ExecuteMeterValuesAsync(
        string payload,
        string messageId = "message-1",
        string clientIdentifier = ClientIdentifier) =>
        _meterValuesAction.Execute(
            CreateCall(OcppActionNames.MeterValues, payload, messageId),
            clientIdentifier);

    private Task<RpcResult> ExecuteStopAsync(
        string payload,
        string messageId = "message-1",
        string clientIdentifier = ClientIdentifier) =>
        _stopAction.Execute(
            CreateCall(OcppActionNames.StopTransaction, payload, messageId),
            clientIdentifier);

    private static OcppCallRequest CreateCall(string action, string payload, string messageId = "message-1") =>
        new(messageId, action, payload);

    private static T ReadResponse<T>(RpcResult result) =>
        JsonSerializer.Deserialize<T>(
            result.Result!.Payload!,
            OcppPayloadSerializer.PayloadJsonOptions)!;

    private static string StartPayload(int connectorId, string idTag, decimal meterStart, DateTime timestamp) =>
        OcppPayloadSerializer.SerializePayload(new StartTransactionRequest
        {
            ConnectorId = connectorId,
            IdTag = idTag,
            MeterStart = meterStart,
            Timestamp = timestamp,
        });

    private static string StopPayload(
        int transactionId,
        decimal meterStop,
        DateTime timestamp,
        string? idTag = null,
        string? reason = null,
        List<MeterValue>? transactionData = null) =>
        OcppPayloadSerializer.SerializePayload(new StopTransactionRequest
        {
            TransactionId = transactionId,
            MeterStop = meterStop,
            Timestamp = timestamp,
            IdTag = idTag,
            Reason = reason,
            TransactionData = transactionData,
        });

    private static string MeterValuesPayload(
        int connectorId,
        int? transactionId,
        params MeterValue[] meterValues) =>
        OcppPayloadSerializer.SerializePayload(new MeterValuesRequest
        {
            ConnectorId = connectorId,
            TransactionId = transactionId,
            MeterValue = [.. meterValues],
        });

    private static MeterValue Meter(DateTime timestamp, params SampledValue[] samples) => new()
    {
        Timestamp = timestamp,
        SampledValue = [.. samples],
    };

    private static SampledValue Sample(
        string value,
        string? measurand = null,
        string? context = null,
        string? location = null,
        string? phase = null,
        string? unit = null,
        string? format = null) => new()
    {
        Value = value,
        Measurand = measurand,
        Context = context,
        Location = location,
        Phase = phase,
        Unit = unit,
        Format = format,
    };

    private async Task<ChargingStation> AddStationAsync(
        string clientIdentifier = ClientIdentifier,
        string? allowedMeasurands = null)
    {
        var account = new Account
        {
            Id = Guid.NewGuid(),
            Name = "Test account",
            Settings = new AccountSettings
            {
                AccountId = Guid.NewGuid(),
                AllowedMeasurands = allowedMeasurands ?? string.Join(",", Enum.GetNames<Measurand>()),
                Account = null!,
            },
        };
        account.Settings.Account = account;

        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = clientIdentifier,
            Model = "Test model",
            Vendor = "Test vendor",
            LatestBootNotificationReason = "PowerUp",
            AccountId = account.Id,
            Account = account,
        };
        _context.Add(station);
        await _context.SaveChangesAsync();
        return station;
    }

    private async Task<DbIdToken> AddTokenAsync(
        ChargingStation station,
        string token,
        DbIdTokenType type = DbIdTokenType.ISO14443,
        DateTime? expiry = null)
    {
        var entity = new DbIdToken
        {
            ChargingStationId = station.Id,
            Token = token,
            IdType = type,
            ExpiryDate = expiry,
        };
        _context.Set<DbIdToken>().Add(entity);
        await _context.SaveChangesAsync();
        return entity;
    }

    private async Task<Ocpp16Transaction> AddTransactionAsync(
        ChargingStation station,
        string presentedToken,
        int connectorId = 1,
        DateTime? startedAt = null,
        decimal meterStart = 100m,
        bool idConfirmed = false,
        TransactionReviewReason? reviewReason = null)
    {
        var transaction = new Ocpp16Transaction
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            StartKey = Guid.NewGuid().ToString(),
            ConnectorId = connectorId,
            PresentedToken = presentedToken,
            AuthorizationStatus = "Accepted",
            StartedAt = startedAt ?? StartTime,
            MeterStartWh = meterStart,
            IdConfirmed = idConfirmed,
            ReviewReason = reviewReason,
            CreatedAt = startedAt ?? StartTime,
            Version = 1,
        };
        _context.Set<Ocpp16Transaction>().Add(transaction);
        await _context.SaveChangesAsync();
        return transaction;
    }

    private async Task<SharedTransaction> AddSharedTransactionAsync(
        ChargingStation station,
        string presentedToken,
        string protocol,
        int connectorId = 1,
        DateTime? startedAt = null,
        decimal meterStart = 100m)
    {
        var transaction = new SharedTransaction
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            Protocol = protocol,
            WireId = Guid.NewGuid().ToString(),
            ConnectorId = connectorId,
            PresentedToken = presentedToken,
            AuthorizationStatus = "Accepted",
            StartedAt = startedAt ?? StartTime,
            MeterStartWh = meterStart,
            CreatedAt = startedAt ?? StartTime,
            Version = 1,
        };
        _context.Set<SharedTransaction>().Add(transaction);
        await _context.SaveChangesAsync();
        return transaction;
    }

    private async Task<List<Ocpp16Transaction>> TransactionsAsync(Guid stationId) =>
        await _context.Set<Ocpp16Transaction>()
            .AsNoTracking()
            .Where(transaction => transaction.ChargingStationId == stationId)
            .OrderBy(transaction => transaction.Number)
            .ToListAsync();

    private async Task<List<Ocpp16TransactionSample>> SamplesAsync(Guid stationId) =>
        await _context.Set<Ocpp16TransactionSample>()
            .AsNoTracking()
            .Where(sample => sample.ChargingStationId == stationId)
            .OrderBy(sample => sample.Timestamp)
            .ToListAsync();

    public void Dispose() => _context.Dispose();

    private sealed class StubAuthorization : IAuthAlgorithm
    {
        public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.Default;

        public int Priority => 0;

        public TokenAuthorizationStatus? Status { get; set; }

        public Func<AuthorizationContext, TokenAuthorizationStatus>? Handler { get; set; }

        public List<AuthorizationContext> Contexts { get; } = [];

        public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
        {
            Contexts.Add(context);
            if (Handler is not null)
            {
                return Task.FromResult(Handler(context));
            }
            if (Status.HasValue)
            {
                return Task.FromResult(Status.Value);
            }
            if (context.IdToken is null)
            {
                return Task.FromResult(TokenAuthorizationStatus.Invalid);
            }
            if (context.IdToken.Blocked)
            {
                return Task.FromResult(TokenAuthorizationStatus.Blocked);
            }
            return Task.FromResult(TokenAuthorizationStatus.Accepted);
        }
    }

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [new Ocpp16EntityModelContributor()])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
            modelBuilder.Entity<Ocpp16Transaction>()
                .Property(transaction => transaction.Number)
                .HasValueGenerator<SequentialNumberGenerator>();
            modelBuilder.Entity<SharedTransaction>()
                .Property(transaction => transaction.Number)
                .HasValueGenerator<SequentialNumberGenerator>();
        }
    }

    private sealed class SequentialNumberGenerator : ValueGenerator<int>
    {
        private static int _next;

        public override bool GeneratesTemporaryValues => false;

        public override int Next(EntityEntry entry) => Interlocked.Increment(ref _next);
    }
}
