using System.Text;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Authorization;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Events;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1.Services;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using Transaction = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.Transaction;

namespace Medinilla.Persistence.Tests;

public class PostgresPersistenceShould : IAsyncLifetime
{
    private static readonly byte[] InitialPassword = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly byte[] ParallelPasswordA = Encoding.UTF8.GetBytes("aaaaaaaaaaaaaaaa");
    private static readonly byte[] ParallelPasswordB = Encoding.UTF8.GetBytes("bbbbbbbbbbbbbbbb");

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
    public async Task ApplyEveryMigrationToAnEmptyDatabaseAndRollThemAllBack()
    {
        if (_database is null) return;

        await using var context = _database.CreateContext();
        var migrations = context.Database.GetMigrations().ToList();
        var applied = (await context.Database.GetAppliedMigrationsAsync()).ToList();

        Assert.NotEmpty(migrations);
        Assert.Equal(migrations, applied);

        await context.Database.MigrateAsync("0");

        Assert.Empty(await context.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task CreateOnlyOneChargerWhenTwoParallelCreateChargerCallsUseOneIdentity()
    {
        if (_database is null) return;

        Guid accountId;
        await using (var setup = _database.CreateContext())
        {
            var service = CreateProvisioningService(setup);
            accountId = await service.CreateAccountAsync("account-1");
        }

        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateProvisioningService(firstContext);
        var secondService = CreateProvisioningService(secondContext);

        var errors = await Task.WhenAll(
            CaptureAsync(async () => await firstService.CreateChargerAsync(
                accountId, "station-1", InitialPassword)),
            CaptureAsync(async () => await secondService.CreateChargerAsync(
                accountId, "station-1", InitialPassword)));

        Assert.Equal(1, errors.Count(error => error is null));
        var duplicate = Assert.Single(errors.Where(error => error is not null));
        Assert.IsType<DuplicateIdentityException>(duplicate);

        await using var verify = _database.CreateContext();
        Assert.Equal(1, await verify.Set<ChargingStation>().CountAsync(
            station => station.ClientIdentifier == "station-1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LetAPasswordChangeWinOverAParallelRotationStep(bool accept)
    {
        if (_database is null) return;

        await using (var setup = _database.CreateContext())
        {
            var service = CreateProvisioningService(setup);
            var accountId = await service.CreateAccountAsync("account-1");
            await service.CreateChargerAsync(accountId, "station-1", InitialPassword);
            if (accept)
            {
                await service.StartRotationAsync("station-1", ParallelPasswordB, "msg-1", replacePending: false);
            }
        }

        var barrier = new SaveChangesBarrier(2);
        await using var passwordContext = _database.CreateContext(barrier);
        await using var rotationContext = _database.CreateContext(barrier);
        var passwordService = CreateProvisioningService(passwordContext);
        var rotationService = CreateProvisioningService(rotationContext);

        var errors = await Task.WhenAll(
            CaptureAsync(async () => await passwordService.SetPasswordAsync("station-1", ParallelPasswordA)),
            CaptureAsync(async () =>
            {
                if (accept)
                {
                    await rotationService.AcceptRotationAsync("station-1", "msg-1");
                }
                else
                {
                    await rotationService.StartRotationAsync(
                        "station-1", ParallelPasswordB, "msg-1", replacePending: false);
                }
            }));

        Assert.All(errors, Assert.Null);
        await using var verify = _database.CreateContext();
        var credential = await verify.Set<ChargerCredential>().SingleAsync();
        Assert.True(ChargerCredentialHasher.Verify(ToRecord(credential), ParallelPasswordA));
        if (accept)
        {
            Assert.Null(credential.PendingKeyVersion);
        }
        else
        {
            Assert.True(credential.PendingKeyVersion is null || credential.PendingKeyVersion > credential.KeyVersion);
        }
    }

    [Fact]
    public async Task UseEveryVersionOnceWhenTwoPasswordsChangeInParallelAndStoreTheLast()
    {
        if (_database is null) return;

        await using (var setup = _database.CreateContext())
        {
            var service = CreateProvisioningService(setup);
            var accountId = await service.CreateAccountAsync("account-1");
            await service.CreateChargerAsync(accountId, "station-1", InitialPassword);
        }

        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateProvisioningService(firstContext);
        var secondService = CreateProvisioningService(secondContext);

        var outcomes = await Task.WhenAll(
            CapturePasswordChangeAsync(firstService, "station-1", ParallelPasswordA),
            CapturePasswordChangeAsync(secondService, "station-1", ParallelPasswordB));

        Assert.All(outcomes, outcome => Assert.Null(outcome.Error));
        Assert.Equal(
            [2, 3],
            outcomes.Select(outcome => outcome.Result!.Version).OrderBy(version => version).ToArray());

        await using var verify = _database.CreateContext();
        var credential = await verify.Set<ChargerCredential>().SingleAsync();
        Assert.Equal(3, credential.Version);
        var winner = Assert.Single(outcomes.Where(outcome => outcome.Result!.Version == 3));
        Assert.True(ChargerCredentialHasher.Verify(ToRecord(credential), winner.Password));
    }

    [Fact]
    public async Task StoreOneStationWhenTwoParallelFirstBootsAutoRegisterTheSameCharger()
    {
        if (_database is null) return;

        await using (var setup = _database.CreateContext())
        {
            var account = new Account { Id = Guid.NewGuid(), Name = "AutoAccount" };
            account.Settings = new AccountSettings
            {
                AccountId = account.Id,
                Account = account,
                AllowedMeasurands = string.Empty,
            };
            setup.Add(account);
            await setup.SaveChangesAsync();
        }

        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateBootingService(firstContext, "AutoAccount");
        var secondService = CreateBootingService(secondContext, "AutoAccount");
        var request = new ChargerBoot("PowerUp", "Vendor", "Model");

        var results = await Task.WhenAll(
            firstService.ProcessBootup("station-1", request),
            secondService.ProcessBootup("station-1", request));

        Assert.All(results, result => Assert.NotEqual(BootupResult.Rejected, result));
        Assert.Contains(BootupResult.FirstBoot, results);

        await using var verify = _database.CreateContext();
        var station = await verify.Set<ChargingStation>().SingleAsync(
            candidate => candidate.ClientIdentifier == "station-1");
        Assert.Equal(RegistrationStatus.Accepted, station.RegistrationStatus);
        Assert.Equal(1, await verify.Set<ChargingStation>().CountAsync());
    }

    [Fact]
    public async Task StoreOneEventWhenTwoParallel201EventsUseTheSameSequenceNumber()
    {
        if (_database is null) return;

        await SeedStationAsync();

        await using (var setup = _database.CreateContext())
        {
            await CreateTransactionService(setup).IngestEvent(
                "station-1",
                CreateTransactionEvent(TransactionEventEnum.Started, 0));
        }

        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);
        var firstService = CreateTransactionService(firstContext);
        var secondService = CreateTransactionService(secondContext);

        var errors = await Task.WhenAll(
            CaptureAsync(async () => await firstService.IngestEvent(
                "station-1", CreateTransactionEvent(TransactionEventEnum.Updated, 1))),
            CaptureAsync(async () => await secondService.IngestEvent(
                "station-1", CreateTransactionEvent(TransactionEventEnum.Updated, 1))));

        Assert.All(errors, Assert.Null);

        await using var verify = _database.CreateContext();
        Assert.Equal(1, await verify.Set<TransactionEvent>().CountAsync(
            stored => stored.TransactionId == "tx-1" && stored.SeqNo == 1));
    }

    [Fact]
    public async Task RecordBothTimesAndConsumptionWhen201StartedAndEndedArriveInParallel()
    {
        if (_database is null) return;
        await SeedStationAsync();

        var started = CreateTransactionEvent(TransactionEventEnum.Started, 0);
        started.MeterValue = [CreateMeter(started.Timestamp, 100m, ReadingContextEnum.TransactionBegin)];
        var ended = CreateTransactionEvent(TransactionEventEnum.Ended, 1);
        ended.MeterValue = [CreateMeter(ended.Timestamp, 150m, ReadingContextEnum.TransactionEnd)];
        var barrier = new SaveChangesBarrier(2);
        await using var firstContext = _database.CreateContext(barrier);
        await using var secondContext = _database.CreateContext(barrier);

        await Task.WhenAll(
            CreateTransactionService(firstContext).IngestEvent("station-1", started),
            CreateTransactionService(secondContext).IngestEvent("station-1", ended));

        await using var verify = _database.CreateContext();
        var snapshot = await verify.Set<TransactionSnapshot>().AsNoTracking().SingleAsync();
        Assert.Equal(started.Timestamp, snapshot.StartedAt);
        Assert.Equal(ended.Timestamp, snapshot.EndedAt);
        Assert.Equal(50m, snapshot.Consumption);
        Assert.Equal(2, await verify.Set<TransactionEvent>().CountAsync());
    }

    private static ChargerProvisioningService CreateProvisioningService(
        MedinillaOcppDbContext context) => new(
        context,
        new NoOpCredentialNotifier(),
        NullLogger<ChargerProvisioningService>.Instance);

    private static ChargingStationBooting CreateBootingService(
        MedinillaOcppDbContext context,
        string? autoRegisterAccountName = null) => new(
        context,
        new NoOpEventEmitter(),
        new BootupEventMapper(),
        new MedinillaCoreOptions { AutoRegisterAccountName = autoRegisterAccountName },
        NullLogger<ChargingStationBooting>.Instance);

    private static TransactionService CreateTransactionService(MedinillaOcppDbContext context) => new(
        NullLogger<ITransactionService>.Instance,
        context,
        new AuthorizationAlgorithmFactory([], NullLogger<AuthorizationAlgorithmFactory>.Instance),
        new UnusedTokenService(),
        new ConsumptionService(),
        new NoOpEventEmitter(),
        new TransactionLifecycleEventMapper(),
        new ConflictRetry(context));

    private static TransactionEventRequest CreateTransactionEvent(
        TransactionEventEnum eventType,
        int seqNo) => new()
    {
        EventType = eventType,
        Timestamp = new DateTime(2026, 11, 1, 12, 0, seqNo, DateTimeKind.Utc),
        TriggerReason = TriggerReasonEnum.Authorized,
        SeqNo = seqNo,
        TransactionInfo = new Transaction { TransactionId = "tx-1" },
    };

    private static MeterValue CreateMeter(DateTime timestamp, decimal value, ReadingContextEnum context) => new()
    {
        Timestamp = timestamp,
        SampledValue = [new SampledValue { Value = value, Context = context }],
    };

    private async Task SeedStationAsync()
    {
        await using var setup = _database!.CreateContext();
        var account = new Account { Id = Guid.NewGuid(), Name = "Test account" };
        account.Settings = new AccountSettings
        {
            AccountId = account.Id,
            Account = account,
            AllowedMeasurands = string.Empty,
        };
        setup.Add(account);
        setup.Add(new ChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Account = account,
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            CreatedAt = DateTime.UtcNow,
        });
        await setup.SaveChangesAsync();
    }

    private static async Task<PasswordChangeOutcome> CapturePasswordChangeAsync(
        ChargerProvisioningService service,
        string clientIdentifier,
        byte[] password)
    {
        try
        {
            return new(await service.SetPasswordAsync(clientIdentifier, password), password, null);
        }
        catch (Exception exception)
        {
            return new(null, password, exception);
        }
    }

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static ChargerCredentialRecord ToRecord(ChargerCredential row) =>
        new(row.Version, row.Revoked, row.Salt, row.Hash, row.Iterations);

    private sealed record PasswordChangeOutcome(
        ChargerCredentialChangeResult? Result,
        byte[] Password,
        Exception? Error);

    private sealed class NoOpCredentialNotifier : IChargerCredentialNotifier
    {
        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpEventEmitter : IApplicationEventEmitter
    {
        public Task TryEmitAsync<TPayload>(
            string eventType,
            DateTimeOffset completedAtUtc,
            Func<TPayload> buildPayload,
            CancellationToken cancellationToken = default)
            where TPayload : IMessage<TPayload> => Task.CompletedTask;
    }

    private sealed class UnusedTokenService : IIdTokenService
    {
        public Task<IssuedToken> GenerateCentralToken(
            string clientIdentifier,
            Guid authUserId,
            long durationSeconds,
            string correlationId) => throw new NotSupportedException();

        public Task ReleaseCentralToken(DbIdToken token) => throw new NotSupportedException();
    }
}
