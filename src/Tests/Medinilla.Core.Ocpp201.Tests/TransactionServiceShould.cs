using System.Globalization;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Authorization;
using Medinilla.Core.Ocpp201.v1.Services;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using KernelTransaction = Medinilla.Core.DataAccess.Relational.Models.Transaction;
using OcppTransaction = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.Transaction;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using IdTokenType = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdTokenType;
using DbIdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;
using OcppIdToken = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdToken;

namespace Medinilla.Core.Ocpp201.Tests;

public class TransactionServiceShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private static readonly DateTime EventTimestamp = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContext _context;
    private readonly DbContextOptions<MedinillaOcppDbContext> _options;
    private readonly Mock<IAuthAlgorithm> _authorization = new(MockBehavior.Strict);
    private readonly Mock<IIdTokenService> _tokenService = new(MockBehavior.Strict);
    private readonly Mock<IConsumptionService> _consumptionService = new();
    private readonly FakeApplicationEventEmitter _eventEmitter = new();
    private readonly TransactionService _service;

    public TransactionServiceShould()
    {
        _options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(_options);
        _authorization.SetupGet(a => a.Algorithm).Returns(AuthorizationAlgorithm.Default);
        _authorization.SetupGet(a => a.Priority).Returns(0);
        _authorization.Setup(a => a.Authorize(It.IsAny<AuthorizationContext>()))
            .ReturnsAsync(TokenAuthorizationStatus.Accepted);
        _service = CreateService(_authorization.Object);
    }

    [Fact]
    public async Task ThrowWhenTheChargingStationDoesNotExist()
    {
        await Assert.ThrowsAsync<AggregateRootNotFoundException>(
            () => _service.IngestEvent(ClientIdentifier, CreateRequest()));

        _authorization.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Never);
        Assert.Empty(_context.ChangeTracker.Entries<TransactionEvent>());
    }

    [Fact]
    public async Task IgnoreAnExistingTransactionAndSequenceBeforeAuthorization()
    {
        var station = await AddStation();
        var existing = new TransactionEvent { TransactionId = "transaction-1", SeqNo = 0 };
        AddExistingEvent(station, existing);
        var request = CreateRequest();
        request.IdToken = new OcppIdToken { Token = "token-1", Type = IdTokenType.ISO14443 };

        var ingestion = await _service.IngestEvent(ClientIdentifier, request);

        Assert.Same(existing, Assert.Single(Events()));
        Assert.Empty(Transactions());
        Assert.Empty(_eventEmitter.Events);
        Assert.Null(ingestion.Response.IdTokenInfo);
        Assert.False(ingestion.WasNewlyIngested);
        _authorization.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Never);
    }

    [Theory]
    [InlineData("another-transaction", 0)]
    [InlineData("transaction-1", 1)]
    public async Task DistinguishEventsByBothTransactionIdAndSequence(string transactionId, int seqNo)
    {
        var station = await AddStation();
        AddExistingEvent(station, new TransactionEvent { TransactionId = "transaction-1", SeqNo = 0 });
        var request = CreateRequest();
        request.TransactionInfo.TransactionId = transactionId;
        request.SeqNo = seqNo;

        await _service.IngestEvent(ClientIdentifier, request);

        Assert.Equal(2, Events().Count);
        Assert.Contains(Events(), e => e.TransactionId == transactionId && e.SeqNo == seqNo);
        _authorization.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Never);
    }

    [Fact]
    public async Task MapEventFieldsAndAssociateTheEventWithItsChargingStation()
    {
        var station = await AddStation();
        var request = CreateRequest();
        request.EventType = TransactionEventEnum.Ended;
        request.TriggerReason = TriggerReasonEnum.RemoteStop;
        request.Timestamp = EventTimestamp.ToLocalTime();
        request.SeqNo = 7;
        request.Offline = true;
        request.NumberOfPhasesUsed = 3;
        request.CableMaxCurrent = 32;
        request.ReservationId = 12;
        request.Evse = new EVSE { Id = 2, ConnectorId = 1 };
        request.TransactionInfo.ChargingState = ChargingStateEnum.SuspendedEVSE;
        request.TransactionInfo.TimeSpentCharging = 600;
        request.TransactionInfo.StoppedReason = ReasonEnum.Remote;
        request.TransactionInfo.RemoteStartId = 42;

        await _service.IngestEvent(ClientIdentifier, request);
        _context.ChangeTracker.DetectChanges();

        var stored = Assert.Single(Events());
        Assert.Equal("transaction-1", stored.TransactionId);
        Assert.Equal(TransactionEventType.Ended, stored.EventType);
        Assert.Equal(TransactionTriggerReason.RemoteStop, stored.TriggerReason);
        Assert.Equal(EventTimestamp, stored.Timestamp);
        Assert.Equal(DateTimeKind.Utc, stored.Timestamp.Kind);
        Assert.Equal(7, stored.SeqNo);
        Assert.Equal(true, stored.Offline);
        Assert.Equal(3, stored.NumberOfPhasesUsed);
        Assert.Equal(32, stored.CableMaxCurrent);
        Assert.Equal(12, stored.ReservationId);
        Assert.Equal(ChargingState.SuspendedEVSE, stored.ChargingState);
        Assert.Equal(600, stored.TimeSpentCharging);
        Assert.Equal(TransactionStoppedReason.Remote, stored.StoppedReason);
        Assert.Equal(42, stored.RemoteStartId);
        Assert.Equal(2, stored.EvseId);
        Assert.Equal(1, stored.ConnectorId);
        Assert.Same(station, stored.ChargingStation);
        Assert.Equal(station.Id, stored.ChargingStationId);
    }

    [Fact]
    public async Task PreserveAbsentOptionalEventFieldsAndHandleMissingMeterValues()
    {
        var station = await AddStation();

        var ingestion = await _service.IngestEvent(ClientIdentifier, CreateRequest());

        var stored = Assert.Single(Events());
        Assert.Equal(TransactionEventType.Started, stored.EventType);
        Assert.Equal(TransactionTriggerReason.Authorized, stored.TriggerReason);
        Assert.Null(stored.Offline);
        Assert.Null(stored.NumberOfPhasesUsed);
        Assert.Null(stored.CableMaxCurrent);
        Assert.Null(stored.ReservationId);
        Assert.Null(stored.ChargingState);
        Assert.Null(stored.TimeSpentCharging);
        Assert.Null(stored.StoppedReason);
        Assert.Null(stored.RemoteStartId);
        Assert.Null(stored.EvseId);
        Assert.Null(stored.ConnectorId);
        Assert.Null(stored.IdToken);
        Assert.Null(stored.AuthorizationStatus);
        Assert.Empty(Samples(station.Id, wireId: null));
        Assert.Null(ingestion.Response.IdTokenInfo);
        Assert.True(ingestion.WasNewlyIngested);
    }

    [Fact]
    public async Task AuthorizeAndAttachTheExistingRequestToken()
    {
        var station = await AddStation();
        station.Location = "garage";
        var token = new DbIdToken { Token = "token-1", IdType = DbIdTokenType.ISO14443 };
        station.IdTokens.Add(token);
        var request = CreateRequest();
        request.IdToken = new OcppIdToken { Token = token.Token, Type = IdTokenType.ISO14443 };
        request.Evse = new EVSE { Id = 2 };

        var ingestion = await _service.IngestEvent(ClientIdentifier, request);

        Assert.Same(token, Assert.Single(Events()).IdToken);
        Assert.Equal(AuthorizeStatus.Accepted, ingestion.Response.IdTokenInfo?.Status);
        Assert.Single(station.IdTokens);
        _authorization.Verify(a => a.Authorize(It.Is<AuthorizationContext>(c =>
            c.IdToken == token && c.EvseId == 2 && c.LocationName == "garage")), Times.Once);
    }

    [Fact]
    public async Task MatchTheRequestTokenCaseInsensitively()
    {
        var station = await AddStation();
        var token = new DbIdToken { Token = "DEADBEEF", IdType = DbIdTokenType.ISO14443 };
        station.IdTokens.Add(token);
        var request = CreateRequest();
        request.IdToken = new OcppIdToken { Token = "deadbeef", Type = IdTokenType.ISO14443 };

        var ingestion = await _service.IngestEvent(ClientIdentifier, request);

        Assert.Same(token, Assert.Single(Events()).IdToken);
        Assert.Equal(AuthorizeStatus.Accepted, ingestion.Response.IdTokenInfo?.Status);
        _authorization.Verify(a => a.Authorize(It.Is<AuthorizationContext>(c => c.IdToken == token)), Times.Once);
    }

    [Fact]
    public async Task RecoverTheTokenFromAnEarlierEventOfTheSameTransaction()
    {
        var station = await AddStation();
        var unrelatedToken = new DbIdToken { Token = "other-token", IdType = DbIdTokenType.ISO14443 };
        var token = new DbIdToken { Token = "token-1", IdType = DbIdTokenType.ISO14443 };
        AddExistingEvent(station, new TransactionEvent
        {
            TransactionId = "other-transaction", SeqNo = 0, IdToken = unrelatedToken,
        });
        AddExistingEvent(station, new TransactionEvent
        {
            TransactionId = "transaction-1", SeqNo = 0, IdToken = token,
        });
        var request = CreateRequest();
        request.EventType = TransactionEventEnum.Updated;
        request.SeqNo = 1;

        var ingestion = await _service.IngestEvent(ClientIdentifier, request);

        var stored = Assert.Single(Events().Where(e =>
            e.TransactionId == "transaction-1" && e.SeqNo == 1));
        Assert.Same(token, stored.IdToken);
        Assert.Null(stored.AuthorizationStatus);
        Assert.Null(ingestion.Response.IdTokenInfo);
        _authorization.Verify(a => a.Authorize(It.Is<AuthorizationContext>(c => c.IdToken == token)), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReleaseTheCentralTokenWhenTheTransactionCompletes(bool includeTokenInEndedEvent)
    {
        var station = await AddStation();
        var token = AddToken(station);
        _tokenService.Setup(s => s.ReleaseCentralToken(token)).Returns(Task.CompletedTask);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Updated, 1));
        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);

        var ingestion = await _service.IngestEvent(ClientIdentifier,
            CreateRequest(TransactionEventEnum.Ended, 2, includeTokenInEndedEvent ? token : null));

        _tokenService.Verify(s => s.ReleaseCentralToken(token), Times.Once);
        Assert.Equal(3, Events().Count);
        var ended = await _context.Set<TransactionEvent>().AsNoTracking()
            .SingleAsync(e => e.EventType == TransactionEventType.Ended);
        Assert.Equal(token.Id, ended.IdTokenId);
        if (includeTokenInEndedEvent)
            Assert.Equal(AuthorizeStatus.Accepted, ingestion.Response.IdTokenInfo?.Status);
        else
            Assert.Null(ingestion.Response.IdTokenInfo);
        Assert.True(ingestion.WasNewlyIngested);
    }

    [Theory]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    [InlineData(5, 7, 6)]
    [InlineData(6, 5, 7)]
    public async Task ReleaseTheCentralTokenWhenOutOfOrderEventsFormAContinuousRange(int first, int second, int third)
    {
        var station = await AddStation();
        var token = AddToken(station);
        _tokenService.Setup(s => s.ReleaseCentralToken(token)).Returns(Task.CompletedTask);
        var eventTypes = new[]
        {
            TransactionEventEnum.Started, TransactionEventEnum.Updated, TransactionEventEnum.Ended,
        };
        var firstSeqNo = Math.Min(first, Math.Min(second, third));

        foreach (var seqNo in new[] { first, second })
        {
            await _service.IngestEvent(ClientIdentifier, CreateRequest(eventTypes[seqNo - firstSeqNo], seqNo, token));
            _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        }

        await _service.IngestEvent(ClientIdentifier, CreateRequest(eventTypes[third - firstSeqNo], third, token));

        _tokenService.Verify(s => s.ReleaseCentralToken(token), Times.Once);
        Assert.Equal(3, await _context.Set<TransactionEvent>().CountAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task KeepTheCentralTokenWhenAContinuousRangeHasNoStartedEvent(int firstSeqNo)
    {
        var station = await AddStation();
        var token = AddToken(station);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Updated, firstSeqNo, token));
        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, firstSeqNo + 1));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.Equal(2, await _context.Set<TransactionEvent>().CountAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(7)]
    public async Task KeepTheCentralTokenForASingleEndedEvent(int seqNo)
    {
        var station = await AddStation();
        var token = AddToken(station);

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, seqNo, token));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        var stored = Assert.Single(await _context.Set<TransactionEvent>().AsNoTracking().ToListAsync());
        Assert.Equal(seqNo, stored.SeqNo);
        Assert.Equal(TransactionEventType.Ended, stored.EventType);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(0, 3)]
    [InlineData(5, 7)]
    public async Task KeepTheCentralTokenWhileSequenceNumbersAreMissing(int firstSeqNo, int endedSeqNo)
    {
        var station = await AddStation();
        var token = AddToken(station);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, firstSeqNo, token));

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, endedSeqNo));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.Equal(2, await _context.Set<TransactionEvent>().CountAsync());
    }

    [Theory]
    [InlineData(TransactionEventEnum.Started)]
    [InlineData(TransactionEventEnum.Updated)]
    public async Task KeepTheCentralTokenUntilAnEndedEventArrives(TransactionEventEnum eventType)
    {
        var station = await AddStation();
        var token = AddToken(station);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));

        await _service.IngestEvent(ClientIdentifier, CreateRequest(eventType, 1));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.Equal(2, Events().Count);
    }

    [Theory]
    [InlineData(DbIdTokenType.EMAID)]
    [InlineData(DbIdTokenType.ISO14443)]
    [InlineData(DbIdTokenType.ISO15693)]
    [InlineData(DbIdTokenType.KeyCode)]
    [InlineData(DbIdTokenType.Local)]
    [InlineData(DbIdTokenType.MacAddress)]
    [InlineData(DbIdTokenType.NoAuthorization)]
    public async Task NeverReleaseNonCentralTokensWhenTheTransactionCompletes(DbIdTokenType type)
    {
        var station = await AddStation();
        var token = AddToken(station, type);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.False(token.Blocked);
        Assert.Equal(2, Events().Count);
    }

    [Theory]
    [InlineData(TransactionEventEnum.Updated, 1)]
    [InlineData(TransactionEventEnum.Ended, 2)]
    public async Task IgnoreOtherTransactionsWhenCheckingCompletion(TransactionEventEnum eventType, int seqNo)
    {
        var station = await AddStation();
        var token = AddToken(station);
        AddExistingEvent(station, new TransactionEvent
        {
            TransactionId = "another-transaction",
            SeqNo = 1,
            EventType = TransactionEventType.Ended,
            IdToken = token,
        });
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));

        await _service.IngestEvent(ClientIdentifier, CreateRequest(eventType, seqNo));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.Equal(3, Events().Count);
    }

    [Fact]
    public async Task NotReleaseATokenWhenTheCompletedTransactionHasNone()
    {
        var station = await AddStation();
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0));

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1));

        _tokenService.Verify(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>()), Times.Never);
        Assert.Equal(2, Events().Count);
        Assert.All(Events(), e => Assert.Null(e.IdToken));
    }

    [Fact]
    public async Task NotReleaseTheCentralTokenAgainForADuplicateEndedEvent()
    {
        var station = await AddStation();
        var token = AddToken(station);
        _tokenService.Setup(s => s.ReleaseCentralToken(token)).Returns(Task.CompletedTask);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));
        var request = CreateRequest(TransactionEventEnum.Ended, 1);
        await _service.IngestEvent(ClientIdentifier, request);

        var ingestion = await _service.IngestEvent(ClientIdentifier, request);

        _tokenService.Verify(s => s.ReleaseCentralToken(token), Times.Once);
        _authorization.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Once);
        Assert.Equal(2, Events().Count);
        Assert.Null(ingestion.Response.IdTokenInfo);
        Assert.False(ingestion.WasNewlyIngested);
    }

    [Theory]
    [InlineData(AuthorizeStatus.Invalid)]
    [InlineData(AuthorizeStatus.Blocked)]
    [InlineData(AuthorizeStatus.Expired)]
    public async Task StoreTheEndedEventAndSnapshotWhenAuthorizationFails(string status)
    {
        var station = await AddStation();
        var token = AddToken(station);
        _consumptionService.Setup(s => s.TryComputeConsumption(It.IsAny<IEnumerable<TransactionSample>>()))
            .ReturnsAsync(8m);
        _tokenService.Setup(s => s.ReleaseCentralToken(token)).Returns(Task.CompletedTask);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));
        _authorization.Setup(a => a.Authorize(It.IsAny<AuthorizationContext>())).ReturnsAsync(Enum.Parse<TokenAuthorizationStatus>(status));

        var ingestion = await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1, token));

        Assert.Equal(status, ingestion.Response.IdTokenInfo?.Status);
        Assert.True(ingestion.WasNewlyIngested);
        Assert.Equal(2, Events().Count);
        var ended = Assert.Single(Events(), e => e.EventType == TransactionEventType.Ended);
        Assert.Equal(status, ended.AuthorizationStatus);
        var snapshot = Assert.Single(Transactions());
        Assert.Equal("transaction-1", snapshot.WireId);
        Assert.Equal(EventTimestamp, snapshot.StartedAt);
        Assert.Equal(EventTimestamp, snapshot.EndedAt);
        Assert.Equal(8m, snapshot.EnergyWh);
        Assert.Contains(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
        _tokenService.Verify(s => s.ReleaseCentralToken(token), Times.Once);
    }

    [Fact]
    public async Task PropagateCentralTokenReleaseFailuresWithoutSavingTheEndedEvent()
    {
        var station = await AddStation();
        var token = AddToken(station);
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));
        var expected = new InvalidOperationException("Simulated release failure");
        _tokenService.Setup(s => s.ReleaseCentralToken(token)).ThrowsAsync(expected);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1)));

        Assert.Same(expected, actual);
        _tokenService.Verify(s => s.ReleaseCentralToken(token), Times.Once);
        var stored = await _context.Set<TransactionEvent>().AsNoTracking().ToListAsync();
        Assert.Equal(TransactionEventType.Started, Assert.Single(stored).EventType);
    }

    [Theory]
    [InlineData(AuthorizeStatus.Invalid)]
    [InlineData(AuthorizeStatus.Blocked)]
    [InlineData(AuthorizeStatus.Expired)]
    public async Task StoreTheEventAndSamplesWhenAuthorizationFails(string status)
    {
        var station = await AddStation();
        var token = AddToken(station);
        _authorization.Setup(a => a.Authorize(It.IsAny<AuthorizationContext>())).ReturnsAsync(Enum.Parse<TokenAuthorizationStatus>(status));
        var request = CreateRequest(token: token);
        request.MeterValue = [CreateMeter(EventTimestamp, new SampledValue { Value = 10m })];

        var ingestion = await _service.IngestEvent(ClientIdentifier, request);

        Assert.Equal(status, ingestion.Response.IdTokenInfo?.Status);
        Assert.True(ingestion.WasNewlyIngested);
        var stored = Assert.Single(Events());
        Assert.Equal(status, stored.AuthorizationStatus);
        Assert.Same(token, stored.IdToken);
        var samples = Assert.Single(Samples(station.Id, "transaction-1"));
        Assert.Equal("Wh", samples.Unit);
        Assert.Single(_context.ChangeTracker.Entries<TransactionSample>());
        Assert.Contains(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionStarted);
    }

    [Fact]
    public async Task StoreAnUnknownRequestTokenEventWithInvalidStatusUsingDefaultAuthorization()
    {
        var station = await AddStation();
        var request = CreateRequest();
        request.IdToken = new OcppIdToken { Token = "unknown", Type = IdTokenType.ISO14443 };

        var ingestion = await CreateService(new DefaultAuthorization()).IngestEvent(ClientIdentifier, request);

        Assert.Equal(AuthorizeStatus.Invalid, ingestion.Response.IdTokenInfo?.Status);
        Assert.True(ingestion.WasNewlyIngested);
        Assert.Empty(station.IdTokens);
        var stored = Assert.Single(Events());
        Assert.Null(stored.IdToken);
        Assert.Equal(AuthorizeStatus.Invalid, stored.AuthorizationStatus);
    }

    [Fact]
    public async Task FlattenAllSamplesAndPreserveEachParentMeterTimestamp()
    {
        var station = await AddStation();
        var firstTimestamp = EventTimestamp.AddMinutes(-2);
        var secondTimestamp = EventTimestamp.AddMinutes(-1);
        var request = CreateRequest();
        request.MeterValue =
        [
            CreateMeter(firstTimestamp.ToLocalTime(),
                new SampledValue { Value = 100m },
                new SampledValue
                {
                    Value = 230m, Measurand = MeasurandEnum.Voltage,
                    Location = LocationEnum.Inlet, UnitOfMeasure = new UnitOfMeasure { Unit = "V" },
                    Context = ReadingContextEnum.SampleClock, Phase = PhaseEnum.L1N,
                }),
            CreateMeter(secondTimestamp, new SampledValue
            {
                Value = 200m, Measurand = MeasurandEnum.EnergyActiveExportRegister,
                Location = LocationEnum.EV,
                Context = ReadingContextEnum.TransactionEnd, Phase = PhaseEnum.L3,
            }),
        ];

        await _service.IngestEvent(ClientIdentifier, request);
        _context.ChangeTracker.DetectChanges();

        var transaction = Assert.Single(Transactions());
        var samples = Samples(station.Id, "transaction-1");
        Assert.Collection(samples,
            sample =>
            {
                Assert.Equal(firstTimestamp, sample.Timestamp);
                Assert.Equal(100m, sample.Value);
                Assert.Equal(Measurand.EnergyActiveImportRegister, sample.Measurand);
                Assert.Equal(MeasurementLocation.Outlet, sample.Location);
                Assert.Equal(ReadingContext.SamplePeriodic, sample.Context);
                Assert.Null(sample.Phase);
            },
            sample =>
            {
                Assert.Equal(firstTimestamp, sample.Timestamp);
                Assert.Equal(230m, sample.Value);
                Assert.Equal(Measurand.Voltage, sample.Measurand);
                Assert.Equal(MeasurementLocation.Inlet, sample.Location);
                Assert.Equal(ReadingContext.SampleClock, sample.Context);
                Assert.Equal(MeasurementPhase.L1N, sample.Phase);
            },
            sample =>
            {
                Assert.Equal(secondTimestamp, sample.Timestamp);
                Assert.Equal(200m, sample.Value);
                Assert.Equal(Measurand.EnergyActiveExportRegister, sample.Measurand);
                Assert.Equal(MeasurementLocation.EV, sample.Location);
                Assert.Equal(ReadingContext.TransactionEnd, sample.Context);
                Assert.Equal(MeasurementPhase.L3, sample.Phase);
            });
        Assert.All(samples, sample =>
        {
            Assert.Equal(DateTimeKind.Utc, sample.Timestamp.Kind);
            Assert.NotEqual(transaction.StartedAt, sample.Timestamp);
            Assert.Equal(transaction.Id, sample.TransactionId);
        });
    }

    [Theory]
    [InlineData(null, ReadingContext.SamplePeriodic)]
    [InlineData(ReadingContextEnum.InterruptionBegin, ReadingContext.InterruptionBegin)]
    [InlineData(ReadingContextEnum.InterruptionEnd, ReadingContext.InterruptionEnd)]
    [InlineData(ReadingContextEnum.Other, ReadingContext.Other)]
    [InlineData(ReadingContextEnum.SampleClock, ReadingContext.SampleClock)]
    [InlineData(ReadingContextEnum.SamplePeriodic, ReadingContext.SamplePeriodic)]
    [InlineData(ReadingContextEnum.TransactionBegin, ReadingContext.TransactionBegin)]
    [InlineData(ReadingContextEnum.TransactionEnd, ReadingContext.TransactionEnd)]
    [InlineData(ReadingContextEnum.Trigger, ReadingContext.Trigger)]
    public async Task MapAndPersistReadingContext(ReadingContextEnum? context, ReadingContext expected)
    {
        await AddStation();
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp, new SampledValue { Value = 10m, Context = context })];

        await _service.IngestEvent(ClientIdentifier, request);

        var stored = await _context.Set<TransactionSample>().AsNoTracking().SingleAsync();
        Assert.Equal(expected, stored.Context);
    }

    [Fact]
    public async Task StoreOnlyTheSamplesWhoseMeasurandIsAllowed()
    {
        var station = await AddStation($"{nameof(Measurand.Voltage)},{nameof(Measurand.EnergyActiveImportRegister)}");
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp,
            new SampledValue { Value = 230m, Measurand = MeasurandEnum.Voltage },
            new SampledValue { Value = 200m, Measurand = MeasurandEnum.EnergyActiveExportRegister },
            new SampledValue { Value = 100m })];

        await _service.IngestEvent(ClientIdentifier, request);

        var stored = Samples(station.Id, "transaction-1");
        Assert.Collection(stored,
            sample =>
            {
                Assert.Equal(230m, sample.Value);
                Assert.Equal(Measurand.Voltage, sample.Measurand);
            },
            sample =>
            {
                Assert.Equal(100m, sample.Value);
                Assert.Equal(Measurand.EnergyActiveImportRegister, sample.Measurand);
            });
    }

    [Fact]
    public async Task StoreAllSamplesWhenNoMeasurandIsConfigured()
    {
        var station = await AddStation(string.Empty);
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp,
            new SampledValue { Value = 230m, Measurand = MeasurandEnum.Voltage })];

        await _service.IngestEvent(ClientIdentifier, request);

        var stored = Assert.Single(Samples(station.Id, "transaction-1"));
        Assert.Equal(Measurand.Voltage, stored.Measurand);
        Assert.Single(_context.ChangeTracker.Entries<TransactionSample>());
    }

    [Fact]
    public async Task IgnoreUnknownMeasurandsInTheAllowedMeasurandsSettings()
    {
        var station = await AddStation($"NotAMeasurand, {nameof(Measurand.Voltage)}");
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp,
            new SampledValue { Value = 230m, Measurand = MeasurandEnum.Voltage },
            new SampledValue { Value = 200m, Measurand = MeasurandEnum.EnergyActiveExportRegister })];

        await _service.IngestEvent(ClientIdentifier, request);

        var stored = Assert.Single(Samples(station.Id, "transaction-1"));
        Assert.Equal(Measurand.Voltage, stored.Measurand);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(PhaseEnum.L1, MeasurementPhase.L1)]
    [InlineData(PhaseEnum.L2, MeasurementPhase.L2)]
    [InlineData(PhaseEnum.L3, MeasurementPhase.L3)]
    [InlineData(PhaseEnum.N, MeasurementPhase.N)]
    [InlineData(PhaseEnum.L1N, MeasurementPhase.L1N)]
    [InlineData(PhaseEnum.L2N, MeasurementPhase.L2N)]
    [InlineData(PhaseEnum.L3N, MeasurementPhase.L3N)]
    [InlineData(PhaseEnum.L1L2, MeasurementPhase.L1L2)]
    [InlineData(PhaseEnum.L2L3, MeasurementPhase.L2L3)]
    [InlineData(PhaseEnum.L3L1, MeasurementPhase.L3L1)]
    public async Task MapAndPersistPhase(PhaseEnum? phase, MeasurementPhase? expected)
    {
        await AddStation();
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp, new SampledValue { Value = 10m, Phase = phase })];

        await _service.IngestEvent(ClientIdentifier, request);

        var stored = await _context.Set<TransactionSample>().AsNoTracking().SingleAsync();
        Assert.Equal(expected, stored.Phase);
    }

    [Theory]
    [InlineData(null, 0, "1.5", "1.5")]
    [InlineData("Wh", 0, "1.5", "1.5")]
    [InlineData("Wh", 3, "1.5", "1500")]
    [InlineData("Wh", -3, "1500", "1.5")]
    [InlineData("kWh", 0, "1.5", "1500")]
    [InlineData("kWh", 3, "1.5", "1500000")]
    [InlineData("kWh", -3, "1.5", "1.5")]
    [InlineData("Wh", 0, "0", "0")]
    [InlineData("Wh", int.MinValue, "1500", "0")]
    [InlineData("Wh", int.MaxValue, "0", "0")]
    public async Task NormalizeEnergyToWh(string? unit, int multiplier, string value, string expected)
    {
        var station = await AddStation();
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp, new SampledValue
        {
            Value = decimal.Parse(value, CultureInfo.InvariantCulture),
            UnitOfMeasure = unit is null ? null! : new UnitOfMeasure { Unit = unit, Multiplier = multiplier },
        })];

        await _service.IngestEvent(ClientIdentifier, request);

        var sample = Assert.Single(Samples(station.Id, "transaction-1"));
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), sample.Value);
    }

    [Fact]
    public async Task AvoidAppendingTheSameEventAndSamplesTwice()
    {
        var station = await AddStation();
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp, new SampledValue { Value = 10m })];

        await _service.IngestEvent(ClientIdentifier, request);
        await _service.IngestEvent(ClientIdentifier, request);

        Assert.Single(Samples(station.Id, "transaction-1"));
        _authorization.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Never);
    }

    [Fact]
    public async Task ComputeConsumptionFromOnlyTheCurrentTransactionsSamplesIncludingTheIncomingEnd()
    {
        var station = await AddStation();
        var begin = CreateRequest();
        begin.MeterValue = [CreateMeter(EventTimestamp, new SampledValue
        {
            Value = 100m,
            Context = ReadingContextEnum.TransactionBegin,
        })];
        await _service.IngestEvent(ClientIdentifier, begin);

        var other = CreateRequest();
        other.TransactionInfo.TransactionId = "another-transaction";
        other.MeterValue = [CreateMeter(EventTimestamp, new SampledValue { Value = 900m })];
        await _service.IngestEvent(ClientIdentifier, other);

        List<TransactionSample>? consumedSamples = null;
        _consumptionService.Setup(s => s.TryComputeConsumption(It.IsAny<IEnumerable<TransactionSample>>()))
            .Callback<IEnumerable<TransactionSample>>(samples => consumedSamples = samples.ToList())
            .ReturnsAsync(5m);

        var end = CreateRequest(TransactionEventEnum.Ended, seqNo: 1);
        end.MeterValue = [CreateMeter(EventTimestamp.AddMinutes(10), new SampledValue
        {
            Value = 105m,
            Context = ReadingContextEnum.TransactionEnd,
        })];
        await _service.IngestEvent(ClientIdentifier, end);

        Assert.NotNull(consumedSamples);
        Assert.Equal(new[] { 100m, 105m }, consumedSamples.Select(s => s.Value).OrderBy(v => v));
        var transaction = Assert.Single(Transactions(), t => t.WireId == "transaction-1");
        Assert.All(consumedSamples, s => Assert.Equal(transaction.Id, s.TransactionId));
        var snapshot = Assert.Single(Transactions(), s => s.WireId == "transaction-1");
        Assert.Equal(5m, snapshot.EnergyWh);
    }

    [Fact]
    public async Task EmitLifecycleEventsOnlyForNewStartedAndEndedEvents()
    {
        var station = await AddStation();
        _consumptionService.Setup(s => s.TryComputeConsumption(It.IsAny<IEnumerable<TransactionSample>>()))
            .ReturnsAsync(12.5m);

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0));
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1));
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1));
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Updated, 2));

        Assert.Collection(
            _eventEmitter.Events,
            started =>
            {
                Assert.Equal(WebhookEventTypes.TransactionStarted, started.EventType);
                var payload = Assert.IsType<TransactionLifecycleEvent>(started.Payload);
                Assert.Equal("transaction-1", payload.TransactionId);
                Assert.Equal(station.AccountId.ToString("D"), payload.AccountId);
                Assert.False(payload.HasConsumptionWh);
                Assert.Equal(EventTimestamp, payload.Timestamp.ToDateTime());
            },
            ended =>
            {
                Assert.Equal(WebhookEventTypes.TransactionEnded, ended.EventType);
                var payload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
                Assert.Equal("transaction-1", payload.TransactionId);
                Assert.True(payload.HasConsumptionWh);
                Assert.Equal(12.5, payload.ConsumptionWh);
                Assert.Equal(EventTimestamp, payload.Timestamp.ToDateTime());
            });
    }

    [Fact]
    public async Task EmitEndedLifecycleWithoutConsumptionWhenItIsUnavailable()
    {
        await AddStation();
        _consumptionService.Setup(s => s.TryComputeConsumption(It.IsAny<IEnumerable<TransactionSample>>()))
            .ReturnsAsync((decimal?)null);

        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0));
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 1));

        var ended = Assert.Single(_eventEmitter.Events, emitted =>
            emitted.EventType == WebhookEventTypes.TransactionEnded);
        var payload = Assert.IsType<TransactionLifecycleEvent>(ended.Payload);
        Assert.False(payload.HasConsumptionWh);
    }

    [Fact]
    public async Task StoreLaterEventsWhenTheTokenExpiresMidTransaction()
    {
        var station = await AddStation();
        var token = AddToken(station, DbIdTokenType.ISO14443);
        token.ExpiryDate = DateTime.UtcNow.AddMinutes(5);
        var service = CreateService(new ConsumptionService(), new DefaultAuthorization(), new ExpiryCheckAlgo());

        var started = await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));
        token.ExpiryDate = DateTime.UtcNow.AddMinutes(-1);
        var updated = await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Updated, 1, token));
        var ended = await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 2, token));

        Assert.Equal(AuthorizeStatus.Accepted, started.Response.IdTokenInfo?.Status);
        Assert.Equal(AuthorizeStatus.Expired, updated.Response.IdTokenInfo?.Status);
        Assert.Equal(AuthorizeStatus.Expired, ended.Response.IdTokenInfo?.Status);
        Assert.True(updated.WasNewlyIngested);
        Assert.True(ended.WasNewlyIngested);
        Assert.Equal(3, Events().Count);
        Assert.Equal(AuthorizeStatus.Expired,
            Assert.Single(Events(), e => e.EventType == TransactionEventType.Ended).AuthorizationStatus);
        Assert.Single(Transactions());
        Assert.Contains(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task KeepTheFirstPresentedTokenWhenTheDriverAuthorizesAfterPluggingIn()
    {
        var station = await AddStation();
        var token = AddToken(station, DbIdTokenType.ISO14443);
        var service = CreateService(new ConsumptionService(), new DefaultAuthorization());

        await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0));
        await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Updated, 1, token));
        token.Blocked = true;
        await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Updated, 2, token));
        await service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Ended, 3, token));

        var transaction = Assert.Single(Transactions());
        Assert.Equal(token.Token, transaction.PresentedToken);
        Assert.Equal(token.Token, transaction.StopToken);
        Assert.Equal(AuthorizeStatus.Accepted, transaction.AuthorizationStatus);
    }

    [Fact]
    public async Task RecordBothTimesAndConsumptionWhenEndedArrivesBeforeStarted()
    {
        var station = await AddStation();
        var service = CreateService(new ConsumptionService());
        var startedAt = EventTimestamp;
        var endedAt = EventTimestamp.AddMinutes(10);
        var endedRequest = CreateRequest(TransactionEventEnum.Ended, 1);
        endedRequest.Timestamp = endedAt;
        endedRequest.MeterValue =
        [
            CreateMeter(endedAt, new SampledValue
            {
                Value = 150m,
                Context = ReadingContextEnum.TransactionEnd,
            }),
        ];
        await service.IngestEvent(ClientIdentifier, endedRequest);

        var afterEnded = Assert.Single(Transactions());
        Assert.Null(afterEnded.StartedAt);
        Assert.Equal(endedAt, afterEnded.EndedAt);
        Assert.Null(afterEnded.EnergyWh);

        var startedRequest = CreateRequest(TransactionEventEnum.Started, 0);
        startedRequest.Timestamp = startedAt;
        startedRequest.MeterValue =
        [
            CreateMeter(startedAt, new SampledValue
            {
                Value = 100m,
                Context = ReadingContextEnum.TransactionBegin,
            }),
        ];
        var ingestion = await service.IngestEvent(ClientIdentifier, startedRequest);

        Assert.True(ingestion.WasNewlyIngested);
        var snapshot = Assert.Single(Transactions());
        Assert.Equal(startedAt, snapshot.StartedAt);
        Assert.Equal(endedAt, snapshot.EndedAt);
        Assert.Equal(50m, snapshot.EnergyWh);
        Assert.Single(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task RecalculateConsumptionWhenALateEventArrivesAfterEnded()
    {
        var station = await AddStation();
        var service = CreateService(new ConsumptionService());
        var started = CreateRequest(TransactionEventEnum.Started, 0);
        started.MeterValue =
        [
            CreateMeter(EventTimestamp, new SampledValue
            {
                Value = 100m,
                Context = ReadingContextEnum.TransactionBegin,
            }),
        ];
        await service.IngestEvent(ClientIdentifier, started);
        var endedAt = EventTimestamp.AddMinutes(10);
        var ended = CreateRequest(TransactionEventEnum.Ended, 1);
        ended.Timestamp = endedAt;
        ended.MeterValue =
        [
            CreateMeter(endedAt, new SampledValue
            {
                Value = 150m,
                Context = ReadingContextEnum.TransactionEnd,
            }),
        ];
        await service.IngestEvent(ClientIdentifier, ended);
        Assert.Equal(50m, Assert.Single(Transactions()).EnergyWh);

        var lateAt = EventTimestamp.AddMinutes(15);
        var late = CreateRequest(TransactionEventEnum.Updated, 2);
        late.Timestamp = lateAt;
        late.MeterValue =
        [
            CreateMeter(lateAt, new SampledValue
            {
                Value = 160m,
                Context = ReadingContextEnum.TransactionEnd,
            }),
        ];
        var ingestion = await service.IngestEvent(ClientIdentifier, late);

        Assert.True(ingestion.WasNewlyIngested);
        var snapshot = Assert.Single(Transactions());
        Assert.Equal(endedAt, snapshot.EndedAt);
        Assert.Equal(60m, snapshot.EnergyWh);
        Assert.Single(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task UpdateTheExistingSnapshotForASecondEndedWithoutASecondEndedWebhook()
    {
        var station = await AddStation();
        var service = CreateService(new ConsumptionService());
        var started = CreateRequest(TransactionEventEnum.Started, 0);
        started.MeterValue =
        [
            CreateMeter(EventTimestamp, new SampledValue
            {
                Value = 100m,
                Context = ReadingContextEnum.TransactionBegin,
            }),
        ];
        await service.IngestEvent(ClientIdentifier, started);
        var firstEndedAt = EventTimestamp.AddMinutes(10);
        var firstEnded = CreateRequest(TransactionEventEnum.Ended, 1);
        firstEnded.Timestamp = firstEndedAt;
        firstEnded.MeterValue =
        [
            CreateMeter(firstEndedAt, new SampledValue
            {
                Value = 150m,
                Context = ReadingContextEnum.TransactionEnd,
            }),
        ];
        await service.IngestEvent(ClientIdentifier, firstEnded);
        var secondEndedAt = EventTimestamp.AddMinutes(12);
        var secondEnded = CreateRequest(TransactionEventEnum.Ended, 2);
        secondEnded.Timestamp = secondEndedAt;
        secondEnded.MeterValue =
        [
            CreateMeter(secondEndedAt, new SampledValue
            {
                Value = 170m,
                Context = ReadingContextEnum.TransactionEnd,
            }),
        ];

        var ingestion = await service.IngestEvent(ClientIdentifier, secondEnded);

        Assert.True(ingestion.WasNewlyIngested);
        var snapshot = Assert.Single(Transactions());
        Assert.Equal(EventTimestamp, snapshot.StartedAt);
        Assert.Equal(secondEndedAt, snapshot.EndedAt);
        Assert.Equal(70m, snapshot.EnergyWh);
        Assert.Single(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
    }

    [Fact]
    public async Task StoreNormalizedNonEnergyUnit()
    {
        var station = await AddStation();
        var request = CreateRequest();
        request.MeterValue = [CreateMeter(EventTimestamp, new SampledValue
        {
            Value = 7m,
            Measurand = MeasurandEnum.PowerActiveImport,
            UnitOfMeasure = new UnitOfMeasure { Unit = "kW" },
        })];

        await _service.IngestEvent(ClientIdentifier, request);

        var sample = Assert.Single(Samples(station.Id, "transaction-1"));
        Assert.Equal(7000m, sample.Value);
        Assert.Equal("W", sample.Unit);
    }

    [Fact]
    public async Task SkipDuplicateSamplesFromLaterEvents()
    {
        var station = await AddStation();
        var started = CreateRequest(TransactionEventEnum.Started, 0);
        started.MeterValue = [CreateMeter(EventTimestamp, new SampledValue
        {
            Value = 100m,
            Context = ReadingContextEnum.SamplePeriodic,
        })];
        await _service.IngestEvent(ClientIdentifier, started);

        var updated = CreateRequest(TransactionEventEnum.Updated, 1);
        updated.MeterValue = [CreateMeter(EventTimestamp, new SampledValue
        {
            Value = 200m,
            Context = ReadingContextEnum.SamplePeriodic,
        })];
        await _service.IngestEvent(ClientIdentifier, updated);

        Assert.Equal(2, Events().Count);
        var sample = Assert.Single(Samples(station.Id, "transaction-1"));
        Assert.Equal(100m, sample.Value);
    }

    [Fact]
    public async Task ReturnTheSavedRunAuthorizationAndEmitOneStartedWebhookAfterARetry()
    {
        var station = await AddStation();
        var token = AddToken(station);
        await _context.SaveChangesAsync();
        _context.ResetSaves();
        _authorization.SetupSequence(a => a.Authorize(It.IsAny<AuthorizationContext>()))
            .ReturnsAsync(TokenAuthorizationStatus.Accepted)
            .ReturnsAsync(TokenAuthorizationStatus.Invalid);
        _context.BeforeSave = attempt => Task.FromResult<Exception?>(
            attempt == 1 ? new DbUpdateConcurrencyException("Simulated concurrency conflict") : null);

        var ingestion = await _service.IngestEvent(
            ClientIdentifier,
            CreateRequest(TransactionEventEnum.Started, 0, token));

        Assert.True(ingestion.WasNewlyIngested);
        Assert.Equal(AuthorizeStatus.Invalid, ingestion.Response.IdTokenInfo?.Status);
        Assert.Equal(AuthorizeStatus.Invalid, Assert.Single(Events()).AuthorizationStatus);
        var transaction = Assert.Single(Transactions());
        Assert.Equal("Invalid", transaction.AuthorizationStatus);
        var webhook = Assert.Single(_eventEmitter.Events);
        Assert.Equal(WebhookEventTypes.TransactionStarted, webhook.EventType);
        Assert.Equal(2, _context.SaveAttempts);
    }

    [Fact]
    public async Task UseConsumptionFromTheSavedRunForTheEndedWebhookAfterARetry()
    {
        var station = await AddStation();
        var token = AddToken(station);
        await _context.SaveChangesAsync();
        _tokenService.Setup(s => s.ReleaseCentralToken(It.IsAny<DbIdToken>())).Returns(Task.CompletedTask);
        _context.ResetSaves();
        await _service.IngestEvent(ClientIdentifier, CreateRequest(TransactionEventEnum.Started, 0, token));

        _consumptionService.SetupSequence(s => s.TryComputeConsumption(It.IsAny<IEnumerable<TransactionSample>>()))
            .ReturnsAsync(99m)
            .ReturnsAsync(5m);
        _authorization.SetupSequence(a => a.Authorize(It.IsAny<AuthorizationContext>()))
            .ReturnsAsync(TokenAuthorizationStatus.Accepted)
            .ReturnsAsync(TokenAuthorizationStatus.Invalid);
        _context.ResetSaves();
        _context.BeforeSave = attempt => Task.FromResult<Exception?>(
            attempt == 1 ? new DbUpdateConcurrencyException("Simulated concurrency conflict") : null);
        var ended = CreateRequest(TransactionEventEnum.Ended, 1, token);
        ended.MeterValue = [CreateMeter(EventTimestamp.AddMinutes(10), new SampledValue
        {
            Value = 150m,
            Context = ReadingContextEnum.TransactionEnd,
        })];

        var ingestion = await _service.IngestEvent(ClientIdentifier, ended);

        Assert.True(ingestion.WasNewlyIngested);
        Assert.Equal(AuthorizeStatus.Invalid, ingestion.Response.IdTokenInfo?.Status);
        Assert.Equal(AuthorizeStatus.Invalid,
            Assert.Single(Events(), e => e.EventType == TransactionEventType.Ended).AuthorizationStatus);
        Assert.Equal(5m, Assert.Single(Transactions()).EnergyWh);
        var webhook = Assert.Single(_eventEmitter.Events, e => e.EventType == WebhookEventTypes.TransactionEnded);
        var payload = Assert.IsType<TransactionLifecycleEvent>(webhook.Payload);
        Assert.True(payload.HasConsumptionWh);
        Assert.Equal(5d, payload.ConsumptionWh);
        Assert.Equal(2, Events().Count);
        Assert.Equal(2, _context.SaveAttempts);
    }

    [Fact]
    public async Task ReloadTheTransactionAfterARetryInsteadOfUsingStaleTrackedData()
    {
        var station = await AddStation();
        var existing = new KernelTransaction
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            Protocol = OcppProtocols.Ocpp201,
            WireId = "transaction-1",
            StartedAt = EventTimestamp,
            CreatedAt = EventTimestamp,
            Version = 1,
        };
        _context.Set<KernelTransaction>().Add(existing);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        _context.ResetSaves();
        _context.BeforeSave = async attempt =>
        {
            if (attempt != 1)
            {
                return null;
            }

            await using var other = new TestDbContext(_options);
            var concurrent = await other.Set<KernelTransaction>().SingleAsync(t => t.Id == existing.Id);
            concurrent.ReviewReason = TransactionReviewReason.SupersededByNewStart;
            concurrent.Version = 2;
            await other.SaveChangesAsync();
            return new DbUpdateConcurrencyException("Simulated concurrency conflict");
        };

        var ingestion = await _service.IngestEvent(
            ClientIdentifier,
            CreateRequest(TransactionEventEnum.Ended, 0));

        Assert.True(ingestion.WasNewlyIngested);
        var stored = Assert.Single(Transactions());
        Assert.Equal(TransactionReviewReason.SupersededByNewStart, stored.ReviewReason);
        Assert.Equal(EventTimestamp, stored.EndedAt);
        Assert.Single(Events());
        Assert.Equal(2, _context.SaveAttempts);
    }

    [Fact]
    public async Task PreserveTransactionCompletionWhenEventEmissionFails()
    {
        var station = await AddStation();
        var emitter = new ApplicationEventEmitter(
            new ThrowingPublisher(),
            NullLogger<ApplicationEventEmitter>.Instance);
        var service = new TransactionService(
            NullLogger<ITransactionService>.Instance,
            _context,
            new AuthorizationAlgorithmFactory(
                [_authorization.Object],
                NullLogger<AuthorizationAlgorithmFactory>.Instance),
            _tokenService.Object,
            _consumptionService.Object,
            emitter,
            new TransactionLifecycleEventMapper(),
            new TransactionRecorder(_context, NullLogger<TransactionRecorder>.Instance),
            new ConflictRetry(_context));

        var result = await service.IngestEvent(ClientIdentifier, CreateRequest());

        Assert.True(result.WasNewlyIngested);
        Assert.Single(Events());
    }

    private TransactionService CreateService(IConsumptionService consumptionService, params IAuthAlgorithm[] algorithms) => new(
        NullLogger<ITransactionService>.Instance,
        _context,
        new AuthorizationAlgorithmFactory(algorithms, NullLogger<AuthorizationAlgorithmFactory>.Instance),
        _tokenService.Object,
        consumptionService,
        _eventEmitter,
        new TransactionLifecycleEventMapper(),
        new TransactionRecorder(_context, NullLogger<TransactionRecorder>.Instance),
        new ConflictRetry(_context));

    private TransactionService CreateService(params IAuthAlgorithm[] algorithms) =>
        CreateService(_consumptionService.Object, algorithms);

    private void AddExistingEvent(ChargingStation station, TransactionEvent @event)
    {
        @event.ChargingStationId = station.Id;
        @event.ChargingStation = station;
        _context.Set<TransactionEvent>().Add(@event);
    }

    private List<TransactionEvent> Events()
    {
        _context.ChangeTracker.DetectChanges();
        var stored = _context.Set<TransactionEvent>().ToList();
        return stored.Concat(_context.Set<TransactionEvent>().Local.Where(e => !stored.Contains(e))).ToList();
    }

    private List<KernelTransaction> Transactions()
    {
        _context.ChangeTracker.DetectChanges();
        var stored = _context.Set<KernelTransaction>().ToList();
        return stored.Concat(_context.Set<KernelTransaction>().Local.Where(t => !stored.Contains(t))).ToList();
    }

    private List<TransactionSample> Samples(Guid stationId, string? wireId)
    {
        _context.ChangeTracker.DetectChanges();
        var stored = _context.Set<TransactionSample>().Where(s => s.ChargingStationId == stationId).ToList();
        var all = stored.Concat(_context.Set<TransactionSample>().Local
            .Where(s => s.ChargingStationId == stationId && !stored.Contains(s))).ToList();
        if (wireId is null)
        {
            return all;
        }

        var transaction = Transactions().FirstOrDefault(t => t.ChargingStationId == stationId && t.WireId == wireId);
        return transaction is null ? [] : all.Where(s => s.TransactionId == transaction.Id).ToList();
    }

    private async Task<ChargingStation> AddStation(string? allowedMeasurands = null)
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
            ClientIdentifier = ClientIdentifier,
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

    private static DbIdToken AddToken(ChargingStation station, DbIdTokenType type = DbIdTokenType.Central)
    {
        var token = new DbIdToken { Token = "token-1", IdType = type };
        station.IdTokens.Add(token);
        return token;
    }

    private static TransactionEventRequest CreateRequest(
        TransactionEventEnum eventType = TransactionEventEnum.Started, int seqNo = 0, DbIdToken? token = null) => new()
    {
        EventType = eventType,
        Timestamp = EventTimestamp,
        TriggerReason = TriggerReasonEnum.Authorized,
        SeqNo = seqNo,
        TransactionInfo = new OcppTransaction { TransactionId = "transaction-1" },
        IdToken = token is null ? null : new OcppIdToken
        {
            Token = token.Token,
            Type = Enum.Parse<IdTokenType>(token.IdType.ToString()),
        },
    };

    private static MeterValue CreateMeter(DateTime timestamp, params SampledValue[] samples) => new()
    {
        Timestamp = timestamp,
        SampledValue = samples.ToList(),
    };

    public void Dispose() => _context.Dispose();

    private sealed class ThrowingPublisher : IChargerEventPublisher
    {
        public Task PublishAsync(
            MedinillaHttpEvent httpEvent,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Redis unavailable");
    }

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [new Ocpp201EntityModelContributor()])
    {
        public int SaveAttempts { get; private set; }

        public Func<int, Task<Exception?>>? BeforeSave { get; set; }

        public void ResetSaves() => SaveAttempts = 0;

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            if (BeforeSave is not null)
            {
                var failure = await BeforeSave(SaveAttempts);
                if (failure is not null)
                {
                    throw failure;
                }
            }

            return await base.SaveChangesAsync(cancellationToken);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            // PostgreSQL JSON storage is unrelated to these ingestion tests and unsupported by InMemory.
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }
}
