using System.Text;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Medinilla.Core.Tests;

public class ChargerProvisioningServiceShould
{
    private static readonly byte[] InitialPassword = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly byte[] NewPassword = Encoding.UTF8.GetBytes("fedcba9876543210");

    [Fact]
    public async Task CreateChargerStoresDefaultsAndAnActiveCredentialAtVersionOne()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);

        var accountId = await service.CreateAccountAsync("Account");
        var result = await service.CreateChargerAsync(accountId, "station-1", InitialPassword);

        Assert.Equal(1, result.Version);
        Assert.True(result.Propagated);
        context.ChangeTracker.Clear();

        var station = await context.Set<ChargingStation>().SingleAsync();
        Assert.Equal(accountId, station.AccountId);
        Assert.Equal("station-1", station.ClientIdentifier);
        Assert.Equal(string.Empty, station.Vendor);
        Assert.Equal(string.Empty, station.Model);
        Assert.Equal(RegistrationStatus.Pending, station.RegistrationStatus);
        Assert.Null(station.ModifiedAt);

        var settings = await context.Set<AccountSettings>().SingleAsync();
        Assert.Equal(accountId, settings.AccountId);
        Assert.Equal(CentralConfig.GetMedinillaConfiguration().DefaultAllowedMeasurands, settings.AllowedMeasurands);
        var tariff = await context.Set<Tariff>().SingleAsync();
        Assert.Equal(CentralConfig.GetMedinillaConfiguration().DefaultUnit.Name, tariff.UnitName);
        Assert.Equal(CentralConfig.GetMedinillaConfiguration().DefaultUnit.Price, (double)tariff.UnitPrice);
        Assert.NotNull(await context.Set<AuthorizationDetails>().SingleAsync());
        var defaultUser = CentralConfig.GetMedinillaConfiguration().DefaultUser;
        var user = await context.Set<AuthorizationUser>().SingleAsync();
        Assert.Equal(defaultUser.DisplayName, user.DisplayName);
        Assert.Equal(defaultUser.Token, (await context.Set<IdToken>().SingleAsync()).Token);

        var credential = await context.Set<ChargerCredential>().SingleAsync();
        Assert.Equal(1, credential.Version);
        Assert.False(credential.Revoked);
        Assert.True(ChargerCredentialHasher.Verify(ToRecord(credential), InitialPassword));

        var notification = Assert.Single(notifier.Calls);
        Assert.Equal("station-1", notification.ChargerId);
        Assert.Equal(1, notification.Record.Version);
        Assert.False(notification.Disconnect);
    }

    [Fact]
    public async Task RaiseTheVersionOnSetAndRevokeAndAllowSettingAPasswordAfterRevoke()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var notifier = new RecordingNotifier();
        var service = CreateService(context, notifier);
        var accountId = await service.CreateAccountAsync("Account");
        await service.CreateChargerAsync(accountId, "station-1", InitialPassword);
        notifier.Calls.Clear();

        var set = await service.SetPasswordAsync("station-1", NewPassword);
        Assert.Equal(2, set.Version);
        Assert.True(set.Propagated);
        await AssertCredentialAsync(options, 2, revoked: false, NewPassword);
        var setNotification = Assert.Single(notifier.Calls);
        Assert.Equal(2, setNotification.Record.Version);
        Assert.True(setNotification.Disconnect);

        notifier.Calls.Clear();
        var revoked = await service.RevokeCredentialAsync("station-1");
        Assert.Equal(3, revoked.Version);
        Assert.True(revoked.Propagated);
        await AssertCredentialAsync(options, 3, revoked: true, password: null);
        var revokeNotification = Assert.Single(notifier.Calls);
        Assert.Equal(3, revokeNotification.Record.Version);
        Assert.True(revokeNotification.Record.Revoked);
        Assert.Empty(revokeNotification.Record.Hash);
        Assert.True(revokeNotification.Disconnect);

        notifier.Calls.Clear();
        var setAgain = await service.SetPasswordAsync("station-1", InitialPassword);
        Assert.Equal(4, setAgain.Version);
        Assert.True(setAgain.Propagated);
        await AssertCredentialAsync(options, 4, revoked: false, InitialPassword);
    }

    [Fact]
    public async Task StartAtVersionOneWhenSettingAPasswordOnAStationWithoutACredential()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var accountId = Guid.NewGuid();
        context.Add(new Account { Id = accountId, Name = "Account" });
        context.Add(new ChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            ClientIdentifier = "station-1",
            Vendor = string.Empty,
            Model = string.Empty,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = CreateService(context, new RecordingNotifier());
        var result = await service.SetPasswordAsync("station-1", NewPassword);

        Assert.Equal(1, result.Version);
        await AssertCredentialAsync(options, 1, revoked: false, NewPassword);
    }

    [Fact]
    public async Task RetryAConcurrencyConflictWithAFreshRead()
    {
        var options = Options();
        using (var setupContext = new TestDbContext(options))
        {
            var setup = CreateService(setupContext, new RecordingNotifier());
            var accountId = await setup.CreateAccountAsync("Account");
            await setup.CreateChargerAsync(accountId, "station-1", InitialPassword);
        }

        var notifier = new RecordingNotifier();
        using var context = new ConflictOnceDbContext(options, async () =>
        {
            await using var other = new TestDbContext(options);
            var row = await other.Set<ChargerCredential>().SingleAsync();
            row.Version = 2;
            await other.SaveChangesAsync();
        });
        var service = CreateService(context, notifier);

        var result = await service.SetPasswordAsync("station-1", NewPassword);

        Assert.Equal(3, result.Version);
        Assert.True(result.Propagated);
        Assert.Equal(2, context.SaveAttempts);
        var notification = Assert.Single(notifier.Calls);
        Assert.Equal(3, notification.Record.Version);
        await AssertCredentialAsync(options, 3, revoked: false, NewPassword);
    }

    [Fact]
    public async Task FailWithAConflictAfterExhaustingTheRetries()
    {
        var options = Options();
        using (var setupContext = new TestDbContext(options))
        {
            var setup = CreateService(setupContext, new RecordingNotifier());
            var accountId = await setup.CreateAccountAsync("Account");
            await setup.CreateChargerAsync(accountId, "station-1", InitialPassword);
        }

        var notifier = new RecordingNotifier();
        using var context = new AlwaysConflictDbContext(options);
        var service = CreateService(context, notifier);

        await Assert.ThrowsAsync<ProvisioningConflictException>(
            () => service.SetPasswordAsync("station-1", NewPassword));

        Assert.Equal(5, context.SaveAttempts);
        Assert.Empty(notifier.Calls);
    }

    [Fact]
    public async Task CallTheNotifierAfterTheCommit()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var setup = CreateService(context, new RecordingNotifier());
        var accountId = await setup.CreateAccountAsync("Account");
        await setup.CreateChargerAsync(accountId, "station-1", InitialPassword);
        context.ChangeTracker.Clear();

        int? storedVersionSeenByNotifier = null;
        var notifier = new CallbackNotifier(async record =>
        {
            await using var other = new TestDbContext(options);
            storedVersionSeenByNotifier = (await other.Set<ChargerCredential>().SingleAsync()).Version;
        });
        var service = CreateService(context, notifier);

        var result = await service.SetPasswordAsync("station-1", NewPassword);

        Assert.True(result.Propagated);
        Assert.Equal(2, storedVersionSeenByNotifier);
    }

    [Fact]
    public async Task CommitAndReportNotPropagatedWhenTheNotifierFails()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var setup = CreateService(context, new RecordingNotifier());
        var accountId = await setup.CreateAccountAsync("Account");
        await setup.CreateChargerAsync(accountId, "station-1", InitialPassword);
        context.ChangeTracker.Clear();

        var service = CreateService(context, new ThrowingNotifier());

        var result = await service.SetPasswordAsync("station-1", NewPassword);

        Assert.False(result.Propagated);
        Assert.Equal(2, result.Version);
        await AssertCredentialAsync(options, 2, revoked: false, NewPassword);
    }

    [Fact]
    public async Task PropagateACommittedChangeEvenWhenTheCallerCancels()
    {
        var options = Options();
        using var context = new TestDbContext(options);
        var setup = CreateService(context, new RecordingNotifier());
        var accountId = await setup.CreateAccountAsync("Account");
        await setup.CreateChargerAsync(accountId, "station-1", InitialPassword);

        using var caller = new CancellationTokenSource();
        using var cancelling = new CancelAfterSaveDbContext(options, caller);
        var notifier = new RecordingNotifier();

        var result = await CreateService(cancelling, notifier).RevokeCredentialAsync("station-1", caller.Token);

        Assert.True(caller.IsCancellationRequested);
        Assert.True(result.Propagated);
        Assert.True(Assert.Single(notifier.Calls).Record.Revoked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportADuplicateOnlyWhenTheIdentityIsTaken(bool identityTaken)
    {
        var options = Options();
        Guid accountId;
        using (var setupContext = new TestDbContext(options))
        {
            accountId = await CreateService(setupContext, new RecordingNotifier()).CreateAccountAsync("Account");
        }

        using var context = new UniqueViolationDbContext(options, async () =>
        {
            if (identityTaken)
            {
                await using var other = new TestDbContext(options);
                await CreateService(other, new RecordingNotifier())
                    .CreateChargerAsync(accountId, "station-1", InitialPassword);
            }
        });
        var service = CreateService(context, new RecordingNotifier());

        var error = await Record.ExceptionAsync(
            () => service.CreateChargerAsync(accountId, "station-1", InitialPassword));

        Assert.IsType(
            identityTaken ? typeof(DuplicateIdentityException) : typeof(ProvisioningConflictException),
            error);
    }

    [Fact]
    public async Task RejectDuplicateIdentitiesAndUnknownAccountsOrChargers()
    {
        using var context = new TestDbContext(Options());
        var service = CreateService(context, new RecordingNotifier());

        var accountId = await service.CreateAccountAsync("Account");
        await Assert.ThrowsAsync<DuplicateIdentityException>(() => service.CreateAccountAsync("Account"));
        await service.CreateChargerAsync(accountId, "station-1", InitialPassword);
        await Assert.ThrowsAsync<DuplicateIdentityException>(
            () => service.CreateChargerAsync(accountId, "station-1", InitialPassword));
        await Assert.ThrowsAsync<AccountNotFoundException>(
            () => service.CreateChargerAsync(Guid.NewGuid(), "station-2", InitialPassword));
        await Assert.ThrowsAsync<ChargerNotFoundException>(
            () => service.SetPasswordAsync("missing-station", InitialPassword));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(41)]
    public async Task RejectPasswordsOutsideSixteenToFortyBytes(int length)
    {
        using var context = new TestDbContext(Options());
        var service = CreateService(context, new RecordingNotifier());

        await Assert.ThrowsAsync<ArgumentException>(() => service.SetPasswordAsync("station-1", new byte[length]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("a|b")]
    [InlineData("a\nb")]
    [InlineData("1234567890123456789012345678901234567890123456789")]
    public async Task RejectIdentitiesOutsideOneToFortyEightCharactersOrWithForbiddenCharacters(string identity)
    {
        using var context = new TestDbContext(Options());
        var service = CreateService(context, new RecordingNotifier());

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAccountAsync(identity));
    }

    private static ChargerCredentialRecord ToRecord(ChargerCredential row) =>
        new(row.Version, row.Revoked, row.Salt, row.Hash, row.Iterations);

    private static async Task AssertCredentialAsync(
        DbContextOptions<MedinillaOcppDbContext> options,
        int expectedVersion,
        bool revoked,
        byte[]? password)
    {
        await using var context = new TestDbContext(options);
        var row = await context.Set<ChargerCredential>().SingleAsync();
        Assert.Equal(expectedVersion, row.Version);
        Assert.Equal(revoked, row.Revoked);
        if (password is null)
        {
            Assert.Empty(row.Hash);
        }
        else
        {
            Assert.True(ChargerCredentialHasher.Verify(ToRecord(row), password));
        }
    }

    private static ChargerProvisioningService CreateService(
        MedinillaOcppDbContext context,
        IChargerCredentialNotifier notifier) =>
        new(context, notifier, NullLogger<ChargerProvisioningService>.Instance);

    private static DbContextOptions<MedinillaOcppDbContext> Options(string? name = null) =>
        new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
            .Options;

    private class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }

    private sealed class ConflictOnceDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        Func<Task> onConflict) : TestDbContext(options)
    {
        public int SaveAttempts { get; private set; }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            if (SaveAttempts == 1)
            {
                await onConflict();
                throw new DbUpdateConcurrencyException("Simulated concurrency conflict");
            }

            return await base.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class AlwaysConflictDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : TestDbContext(options)
    {
        public int SaveAttempts { get; private set; }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            throw new DbUpdateConcurrencyException("Simulated concurrency conflict");
        }
    }

    private sealed class CancelAfterSaveDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        CancellationTokenSource caller) : TestDbContext(options)
    {
        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            var saved = await base.SaveChangesAsync(cancellationToken);
            await caller.CancelAsync();
            return saved;
        }
    }

    private sealed class UniqueViolationDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        Func<Task> beforeFailure) : TestDbContext(options)
    {
        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            await beforeFailure();
            throw new DbUpdateException(
                "Simulated unique violation",
                new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation));
        }
    }

    private sealed record Notification(
        string ChargerId,
        ChargerCredentialRecord Record,
        bool Disconnect);

    private sealed class RecordingNotifier : IChargerCredentialNotifier
    {
        public List<Notification> Calls { get; } = [];

        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add(new Notification(chargerId, record, disconnect));
            return Task.CompletedTask;
        }
    }

    private sealed class CallbackNotifier(
        Func<ChargerCredentialRecord, Task> callback) : IChargerCredentialNotifier
    {
        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default) => callback(record);
    }

    private sealed class ThrowingNotifier : IChargerCredentialNotifier
    {
        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated propagation failure");
    }
}
