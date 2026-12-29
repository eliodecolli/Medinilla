using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using System.Text;
using DbChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Tests;

public class ChargingStationBootingShould
{
    [Theory]
    [InlineData(null)]
    [InlineData("Voltage")]
    [InlineData("")]
    public async Task InitializeMissingAccountSettingsFromDefaultsWithoutOverwritingExistingSettings(
        string? allowedMeasurands)
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        var account = new Account { Id = Guid.NewGuid(), Name = "MedinillaTest-Core" };
        if (allowedMeasurands is not null)
        {
            account.Settings = new AccountSettings
            {
                AccountId = account.Id,
                Account = account,
                AllowedMeasurands = allowedMeasurands,
            };
        }

        context.Add(account);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = CreateService(context, new FakeApplicationEventEmitter(), "MedinillaTest-Core");
        var request = CreateRequest();

        var result = await service.ProcessBootup("station-1", request);

        Assert.Equal(BootupResult.FirstBoot, result);
        context.ChangeTracker.Clear();
        var settings = await context.Set<AccountSettings>().SingleAsync();
        Assert.Equal(account.Id, settings.AccountId);
        var defaults = CentralConfig.GetMedinillaConfiguration().DefaultAllowedMeasurands;
        Assert.False(string.IsNullOrWhiteSpace(defaults));
        Assert.Equal(allowedMeasurands ?? defaults, settings.AllowedMeasurands);

        // A second station on the account must reuse the same settings.
        await service.ProcessBootup("station-2", request);
        Assert.Equal(settings, await context.Set<AccountSettings>().SingleAsync());
        Assert.Equal(allowedMeasurands ?? defaults, settings.AllowedMeasurands);
    }

    [Fact]
    public async Task EmitBootupAfterACommittedFirstBoot()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        var account = new Account { Id = Guid.NewGuid(), Name = "MedinillaTest-Core" };
        context.Add(account);
        await context.SaveChangesAsync();

        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter, "MedinillaTest-Core");

        await service.ProcessBootup("station-1", CreateRequest());

        var emitted = Assert.Single(emitter.Events);
        Assert.Equal(WebhookEventTypes.ChargerBootup, emitted.EventType);
        var payload = Assert.IsType<BootupEvent>(emitted.Payload);
        Assert.Equal("station-1", payload.ChargerId);
        Assert.Equal(account.Id.ToString("D"), payload.AccountId);
        Assert.Equal("PowerUp", payload.BootReason);
        Assert.Equal("Vendor", payload.VendorName);
        Assert.Equal("Model", payload.Model);
        var stored = context.Set<DbChargingStation>().Single();
        Assert.NotNull(stored.ModifiedAt);
        Assert.Equal(stored.ModifiedAt.Value, payload.Timestamp.ToDateTime());
        Assert.Equal(RegistrationStatus.Accepted, stored.RegistrationStatus);
    }

    [Fact]
    public async Task StoreAndEmitABootWithoutAReason()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        var account = new Account { Id = Guid.NewGuid(), Name = "MedinillaTest-Core" };
        context.Add(account);
        await context.SaveChangesAsync();

        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter, "MedinillaTest-Core");

        await service.ProcessBootup("station-1", new ChargerBoot(null, "Vendor", "Model"));

        var emitted = Assert.Single(emitter.Events);
        var payload = Assert.IsType<BootupEvent>(emitted.Payload);
        Assert.False(payload.HasBootReason);
        var stored = context.Set<DbChargingStation>().Single();
        Assert.Null(stored.LatestBootNotificationReason);
    }

    [Fact]
    public async Task AcceptAnExistingPendingStationOnBoot()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        context.Add(new DbChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
            RegistrationStatus = RegistrationStatus.Pending,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = CreateService(context, new FakeApplicationEventEmitter());

        await service.ProcessBootup("station-1", CreateRequest());

        context.ChangeTracker.Clear();
        var stored = context.Set<DbChargingStation>().Single();
        Assert.Equal(RegistrationStatus.Accepted, stored.RegistrationStatus);
    }

    [Fact]
    public async Task RejectAnUnknownChargerWithoutStoringAnythingWhenAutoRegistrationIsOff()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        context.Add(new Account { Id = Guid.NewGuid(), Name = "MedinillaTest-Core" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter);

        var result = await service.ProcessBootup("station-1", CreateRequest());

        Assert.Equal(BootupResult.Rejected, result);
        Assert.Empty(context.Set<DbChargingStation>());
        Assert.Empty(emitter.Events);
    }

    [Fact]
    public async Task CreateAnUnknownChargerUnderTheConfiguredAccountWhenAutoRegistrationIsOn()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        var account = new Account { Id = Guid.NewGuid(), Name = "AutoAccount" };
        context.Add(account);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter, "AutoAccount");

        var result = await service.ProcessBootup("station-1", CreateRequest());

        Assert.Equal(BootupResult.FirstBoot, result);
        context.ChangeTracker.Clear();
        var stored = context.Set<DbChargingStation>().Single();
        Assert.Equal(account.Id, stored.AccountId);
        Assert.Equal("Vendor", stored.Vendor);
        Assert.Equal("Model", stored.Model);
        Assert.Equal(RegistrationStatus.Accepted, stored.RegistrationStatus);
        Assert.NotNull(stored.ModifiedAt);
        Assert.Single(emitter.Events);
    }

    [Fact]
    public async Task ReportFirstBootAndUpdateVendorAndModelForAProvisionedCharger()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        var notifier = new NoOpNotifier();
        var provisioning = new ChargerProvisioningService(
            context,
            notifier,
            NullLogger<ChargerProvisioningService>.Instance);
        var accountId = await provisioning.CreateAccountAsync("Account");
        var password = Encoding.UTF8.GetBytes("0123456789abcdef");
        await provisioning.CreateChargerAsync(accountId, "station-1", password);
        context.ChangeTracker.Clear();

        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter);

        var first = await service.ProcessBootup("station-1", CreateRequest());
        Assert.Equal(BootupResult.FirstBoot, first);
        context.ChangeTracker.Clear();
        var stored = context.Set<DbChargingStation>().Single();
        Assert.Equal("Vendor", stored.Vendor);
        Assert.Equal("Model", stored.Model);
        Assert.Equal(RegistrationStatus.Accepted, stored.RegistrationStatus);
        Assert.NotNull(stored.ModifiedAt);
        var credential = context.Set<ChargerCredential>().Single();
        Assert.Equal(1, credential.Version);
        Assert.False(credential.Revoked);

        var second = await service.ProcessBootup("station-1", new ChargerBoot("PowerUp", "NewVendor", "NewModel"));
        Assert.Equal(BootupResult.Ok, second);
        context.ChangeTracker.Clear();
        stored = context.Set<DbChargingStation>().Single();
        Assert.Equal("NewVendor", stored.Vendor);
        Assert.Equal("NewModel", stored.Model);
    }

    [Fact]
    public async Task ReadTheStationAgainWhenAutoRegistrationLosesTheUniqueIndexRace()
    {
        var databaseName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        Guid accountId;
        using (var seed = new TestDbContext(options))
        {
            var account = new Account { Id = Guid.NewGuid(), Name = "AutoAccount" };
            accountId = account.Id;
            seed.Add(account);
            await seed.SaveChangesAsync();
        }

        using var context = new UniqueViolationOnceDbContext(options, async () =>
        {
            await using var other = new TestDbContext(options);
            other.Add(new DbChargingStation
            {
                Id = Guid.NewGuid(),
                AccountId = accountId,
                ClientIdentifier = "station-1",
                Vendor = "OldVendor",
                Model = "OldModel",
                RegistrationStatus = RegistrationStatus.Pending,
                CreatedAt = DateTime.UtcNow,
                ModifiedAt = DateTime.UtcNow,
            });
            await other.SaveChangesAsync();
        });
        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter, "AutoAccount");

        var result = await service.ProcessBootup("station-1", CreateRequest());

        Assert.Equal(BootupResult.Ok, result);
        context.ChangeTracker.Clear();
        var stored = context.Set<DbChargingStation>().Single();
        Assert.Equal("Vendor", stored.Vendor);
        Assert.Equal("Model", stored.Model);
        Assert.Equal(RegistrationStatus.Accepted, stored.RegistrationStatus);
        Assert.Single(emitter.Events);
    }

    [Fact]
    public async Task NotEmitBootupWhenPersistenceFails()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new FailingDbContext(options);
        context.Add(new DbChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
        });
        await context.SaveChangesAsync();
        context.FailSaves = true;

        var emitter = new FakeApplicationEventEmitter();
        var service = CreateService(context, emitter);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessBootup("station-1", CreateRequest()));

        Assert.Empty(emitter.Events);
    }

    private static ChargingStationBooting CreateService(
        MedinillaOcppDbContext context,
        FakeApplicationEventEmitter emitter,
        string? autoRegisterAccountName = null) => new(
        context,
        emitter,
        new BootupEventMapper(),
        new MedinillaCoreOptions { AutoRegisterAccountName = autoRegisterAccountName },
        NullLogger<ChargingStationBooting>.Instance);

    private static ChargerBoot CreateRequest() => new(
        Reason: "PowerUp",
        Vendor: "Vendor",
        Model: "Model");

    private sealed class NoOpNotifier : IChargerCredentialNotifier
    {
        public Task ChangedAsync(
            string chargerId,
            ChargerCredentialRecord record,
            bool disconnect,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }

    private sealed class UniqueViolationOnceDbContext(
        DbContextOptions<MedinillaOcppDbContext> options,
        Func<Task> onConflict) : TestDbContext(options)
    {
        private bool _thrown;

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (!_thrown)
            {
                _thrown = true;
                await onConflict();
                throw new DbUpdateException(
                    "duplicate key value violates unique constraint",
                    new PostgresException(
                        "duplicate key value violates unique constraint",
                        "ERROR",
                        "ERROR",
                        PostgresErrorCodes.UniqueViolation));
            }

            return await base.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class FailingDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : TestDbContext(options)
    {
        public bool FailSaves { get; set; }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            FailSaves
                ? throw new InvalidOperationException("Simulated persistence failure")
                : base.SaveChangesAsync(cancellationToken);
    }
}
