using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;

namespace Medinilla.Persistence.Tests;

public class PostgresTransactionsShould : IAsyncLifetime
{
    private const string ClientIdentifier = "station-1";
    private static readonly byte[] Password = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly DateTime StartTime = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    private PostgresTestDatabase? _database;

    public async Task InitializeAsync()
    {
        _database = await PostgresTestDatabase.CreateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReturnOneIdAndOneStartedWebhookWhenTwoParallelStartsUseTheSameStartKey()
    {
        if (_database is null) return;
        await SeedStationAsync();

        var emitter = new RecordingEventEmitter();
        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateService(firstContext, emitter);
        var secondService = CreateService(secondContext, emitter);
        var request = StartRequest(1, "deadbeef", 100m, StartTime);

        var responses = await Task.WhenAll(
            firstService.StartTransaction(ClientIdentifier, request),
            secondService.StartTransaction(ClientIdentifier, request));

        Assert.Equal(responses[0].TransactionId, responses[1].TransactionId);
        Assert.True(responses[0].TransactionId > 0);
        Assert.All(responses, response =>
            Assert.Equal(AuthorizeStatusEnum.Accepted, response.IdTagInfo.Status));
        var started = Assert.IsType<TransactionLifecycleEvent>(
            Assert.Single(emitter.For(WebhookEventTypes.TransactionStarted)));
        Assert.Equal(0, emitter.Count(WebhookEventTypes.TransactionEnded));
        Assert.Equal(
            responses[0].TransactionId.ToString(CultureInfo.InvariantCulture),
            started.TransactionId);
        Assert.Equal(ClientIdentifier, started.ChargerId);

        await using var verify = _database.CreateContext();
        var stored = await verify.Set<Ocpp16Transaction>().AsNoTracking().SingleAsync();
        Assert.Equal(responses[0].TransactionId, stored.Number);
        Assert.Equal("Accepted", stored.AuthorizationStatus);
    }

    [Fact]
    public async Task SendOneEndedWebhookWhenTheSameStopArrivesTwiceInParallel()
    {
        if (_database is null) return;
        await SeedStationAsync();

        int transactionId;
        await using (var setup = _database.CreateContext())
        {
            var start = await CreateService(setup, new RecordingEventEmitter()).StartTransaction(
                ClientIdentifier,
                StartRequest(1, "deadbeef", 100m, StartTime));
            transactionId = start.TransactionId;
        }

        var emitter = new RecordingEventEmitter();
        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateService(firstContext, emitter);
        var secondService = CreateService(secondContext, emitter);
        var endedAt = StartTime.AddMinutes(10);
        var request = StopRequest(transactionId, 200m, endedAt, idTag: "deadbeef");

        var responses = await Task.WhenAll(
            firstService.StopTransaction(ClientIdentifier, request),
            secondService.StopTransaction(ClientIdentifier, request));

        Assert.All(responses, response =>
            Assert.Equal(AuthorizeStatusEnum.Accepted, response.IdTagInfo!.Status));
        var ended = Assert.IsType<TransactionLifecycleEvent>(
            Assert.Single(emitter.For(WebhookEventTypes.TransactionEnded)));
        Assert.Equal(0, emitter.Count(WebhookEventTypes.TransactionStarted));
        Assert.Equal(
            transactionId.ToString(CultureInfo.InvariantCulture),
            ended.TransactionId);
        Assert.True(ended.HasConsumptionWh);
        Assert.Equal(100d, ended.ConsumptionWh);
        Assert.False(ended.HasReviewReason);

        await using var verify = _database.CreateContext();
        var stored = await verify.Set<Ocpp16Transaction>().AsNoTracking().SingleAsync();
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(200m, stored.MeterStopWh);
        Assert.Equal(100m, stored.EnergyWh);
        Assert.Null(stored.ReviewReason);
    }

    [Fact]
    public async Task StoreOneSampleWhenTheSameMeterValuesArriveTwiceInParallel()
    {
        if (_database is null) return;
        await SeedStationAsync();

        int transactionId;
        await using (var setup = _database.CreateContext())
        {
            var start = await CreateService(setup, new RecordingEventEmitter()).StartTransaction(
                ClientIdentifier,
                StartRequest(1, "deadbeef", 100m, StartTime));
            transactionId = start.TransactionId;
        }

        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateService(firstContext, new RecordingEventEmitter());
        var secondService = CreateService(secondContext, new RecordingEventEmitter());
        var request = new MeterValuesRequest
        {
            ConnectorId = 1,
            TransactionId = transactionId,
            MeterValue =
            [
                new MeterValue
                {
                    Timestamp = StartTime.AddMinutes(5),
                    SampledValue = [new SampledValue { Value = "120" }],
                },
            ],
        };

        var responses = await Task.WhenAll(
            firstService.MeterValues(ClientIdentifier, request),
            secondService.MeterValues(ClientIdentifier, request));

        Assert.All(responses, Assert.NotNull);
        await using var verify = _database.CreateContext();
        var stored = await verify.Set<Ocpp16Transaction>().AsNoTracking().SingleAsync();
        var sample = await verify.Set<Ocpp16TransactionSample>()
            .AsNoTracking()
            .SingleAsync();
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(stored.Id, sample.TransactionId);
        Assert.Equal(1, sample.ConnectorId);
        Assert.Equal(StartTime.AddMinutes(5), sample.Timestamp);
        Assert.Equal(120m, sample.Value);
    }

    [Fact]
    public async Task StoreOneUnmatchedStopAndOneEndedWebhookWhenTheUnknownStopArrivesTwiceInParallel()
    {
        if (_database is null) return;
        await SeedStationAsync();

        var emitter = new RecordingEventEmitter();
        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateService(firstContext, emitter);
        var secondService = CreateService(secondContext, emitter);
        var request = StopRequest(987654, 200m, StartTime);

        var responses = await Task.WhenAll(
            firstService.StopTransaction(ClientIdentifier, request),
            secondService.StopTransaction(ClientIdentifier, request));

        Assert.All(responses, response => Assert.Null(response.IdTagInfo));
        var ended = Assert.IsType<TransactionLifecycleEvent>(
            Assert.Single(emitter.For(WebhookEventTypes.TransactionEnded)));
        Assert.Equal(0, emitter.Count(WebhookEventTypes.TransactionStarted));
        Assert.Equal("UnknownTransactionId", ended.ReviewReason);
        Assert.False(ended.HasConsumptionWh);

        await using var verify = _database.CreateContext();
        var stored = await verify.Set<Ocpp16Transaction>().AsNoTracking().SingleAsync();
        Assert.Equal(TransactionReviewReason.UnknownTransactionId, stored.ReviewReason);
        Assert.Equal(StartTime, stored.EndedAt);
        Assert.Equal(200m, stored.MeterStopWh);
        Assert.Equal(
            stored.Number.ToString(CultureInfo.InvariantCulture),
            ended.TransactionId);
    }

    [Fact]
    public async Task AssignDifferentNumbersWhenTwoDifferentStartsArriveInParallel()
    {
        if (_database is null) return;
        await SeedStationAsync();

        var emitter = new RecordingEventEmitter();
        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateService(firstContext, emitter);
        var secondService = CreateService(secondContext, emitter);

        var responses = await Task.WhenAll(
            firstService.StartTransaction(
                ClientIdentifier, StartRequest(1, "deadbeef", 100m, StartTime)),
            secondService.StartTransaction(
                ClientIdentifier, StartRequest(2, "deadbeef", 100m, StartTime)));

        Assert.True(responses[0].TransactionId > 0);
        Assert.True(responses[1].TransactionId > 0);
        Assert.NotEqual(responses[0].TransactionId, responses[1].TransactionId);
        Assert.Equal(2, emitter.Count(WebhookEventTypes.TransactionStarted));

        await using var verify = _database.CreateContext();
        var numbers = await verify.Set<Ocpp16Transaction>()
            .AsNoTracking()
            .OrderBy(transaction => transaction.Number)
            .Select(transaction => transaction.Number)
            .ToListAsync();
        var expected = responses
            .Select(response => response.TransactionId)
            .OrderBy(number => number)
            .ToArray();
        Assert.Equal(expected, numbers.ToArray());
    }

    private async Task SeedStationAsync()
    {
        await using var setup = _database!.CreateContext();
        var service = new ChargerProvisioningService(
            setup,
            new NoOpCredentialNotifier(),
            NullLogger<ChargerProvisioningService>.Instance);
        var accountId = await service.CreateAccountAsync("account-1");
        await service.CreateChargerAsync(accountId, ClientIdentifier, Password);
    }

    private static TransactionService CreateService(
        MedinillaOcppDbContext context,
        IApplicationEventEmitter eventEmitter) => new(
        NullLogger<TransactionService>.Instance,
        context,
        new AuthorizationAlgorithmFactory(
            [
                new EvseCheckAlgo(),
                new ExpiryCheckAlgo(),
                new DefaultAuthorization(),
                new LocationCheckAlgo(),
                new DateRangeCheckAlgo(),
                new CreditCheckAlgo(),
            ],
            NullLogger<AuthorizationAlgorithmFactory>.Instance),
        new NoOpTokenService(),
        eventEmitter,
        new TransactionLifecycleEventMapper(),
        new Ocpp16MeterValueMapper(NullLogger<Ocpp16MeterValueMapper>.Instance),
        new Ocpp16SampleStore(context, NullLogger<Ocpp16SampleStore>.Instance),
        new ConflictRetry(context));

    private static StartTransactionRequest StartRequest(
        int connectorId,
        string idTag,
        decimal meterStart,
        DateTime timestamp) => new()
    {
        ConnectorId = connectorId,
        IdTag = idTag,
        MeterStart = meterStart,
        Timestamp = timestamp,
    };

    private static StopTransactionRequest StopRequest(
        int transactionId,
        decimal meterStop,
        DateTime timestamp,
        string? idTag = null) => new()
    {
        TransactionId = transactionId,
        MeterStop = meterStop,
        Timestamp = timestamp,
        IdTag = idTag,
    };

    private sealed class RecordingEventEmitter : IApplicationEventEmitter
    {
        private readonly ConcurrentQueue<(string EventType, object Payload)> _events = new();

        public int Count(string eventType) =>
            _events.Count(published => published.EventType == eventType);

        public IReadOnlyList<object> For(string eventType) =>
            _events
                .Where(published => published.EventType == eventType)
                .Select(published => published.Payload)
                .ToList();

        public Task TryEmitAsync<TPayload>(
            string eventType,
            DateTimeOffset completedAtUtc,
            Func<TPayload> buildPayload,
            CancellationToken cancellationToken = default)
            where TPayload : IMessage<TPayload>
        {
            _events.Enqueue((eventType, buildPayload()));
            return Task.CompletedTask;
        }
    }

    private sealed class NoOpCredentialNotifier : IChargerCredentialNotifier
    {
        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpTokenService : IIdTokenService
    {
        public Task<IssuedToken> GenerateCentralToken(
            string clientIdentifier,
            Guid authUserId,
            long durationSeconds,
            string correlationId) => throw new NotSupportedException();

        public Task ReleaseCentralToken(DbIdToken token) => Task.CompletedTask;
    }
}
