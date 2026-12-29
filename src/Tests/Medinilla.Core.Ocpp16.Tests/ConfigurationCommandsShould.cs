using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp16.Commands.Ocpp16;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Abstractions.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp16.Tests;

public class ConfigurationCommandsShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContext _context;
    private readonly RecordingLogger<GetConfigurationCommand> _getLogger = new();
    private readonly RecordingLogger<ChangeConfigurationCommand> _changeLogger = new();
    private readonly RecordingLogger<Ocpp16ConfigurationStore> _storeLogger = new();
    private readonly Ocpp16ConfigurationStore _store;
    private readonly Mock<IChargerCredentialRotationService> _rotations = new();

    public ConfigurationCommandsShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _store = new Ocpp16ConfigurationStore(
            _storeLogger,
            _context,
            new ConflictRetry(_context),
            new FixedTimeProvider(Now));
    }

    [Fact]
    public async Task ApplyGetConfigurationReplyUpdatesDeletesAndKeepsKeys()
    {
        var station = await AddStationAsync();
        var otherStation = await AddStationAsync("station-2");
        var oldTime = Now.AddHours(-1);
        _context.Set<StoredConfigurationKey>().AddRange(
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                Key = "KeepMe",
                Value = "keep",
                ReadOnly = true,
                RebootRequired = true,
                UpdatedAt = oldTime,
            },
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                Key = "UpdateMe",
                Value = "old",
                ReadOnly = false,
                RebootRequired = true,
                UpdatedAt = oldTime,
            },
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                Key = "DeleteMe",
                Value = "gone",
                ReadOnly = false,
                RebootRequired = false,
                UpdatedAt = oldTime,
            },
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = otherStation.Id,
                Key = "UpdateMe",
                Value = "other",
                ReadOnly = false,
                RebootRequired = false,
                UpdatedAt = oldTime,
            });
        await _context.SaveChangesAsync();
        var longKey = new string('K', 51);
        var longValue = new string('V', 501);
        var payload = $$"""
            {
              "configurationKey": [
                {"key":"UpdateMe","readonly":true,"value":"new"},
                {"key":"KeyWithoutValue","readonly":false},
                {"key":"updateme","readonly":true,"value":"final"},
                {"key":"{{longKey}}","readonly":false,"value":"x"},
                {"key":"OverlongValue","readonly":false,"value":"{{longValue}}"}
              ],
              "unknownKey": ["DeleteMe", " MissingKey ", "deleteME"]
            }
            """;
        var command = new GetConfigurationCommand(_getLogger, _store);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-get", payload));

        Assert.False(outcome.Failed);
        var rows = await _context.Set<StoredConfigurationKey>()
            .AsNoTracking()
            .Where(key => key.ChargingStationId == station.Id)
            .ToListAsync();
        Assert.Equal(3, rows.Count);
        var updated = Assert.Single(rows, key => key.NormalizedKey == "UPDATEME");
        Assert.Equal("updateme", updated.Key);
        Assert.Equal("final", updated.Value);
        Assert.True(updated.ReadOnly);
        Assert.True(updated.RebootRequired);
        Assert.Equal(Now, updated.UpdatedAt);
        var kept = Assert.Single(rows, key => key.Key == "KeepMe");
        Assert.Equal("keep", kept.Value);
        Assert.Equal(oldTime, kept.UpdatedAt);
        var withoutValue = Assert.Single(rows, key => key.Key == "KeyWithoutValue");
        Assert.Null(withoutValue.Value);
        Assert.False(withoutValue.ReadOnly);
        Assert.False(withoutValue.RebootRequired);
        Assert.Equal(Now, withoutValue.UpdatedAt);
        Assert.DoesNotContain(rows, key => key.Key == "DeleteMe");
        Assert.DoesNotContain(rows, key => key.Key == longKey);
        Assert.DoesNotContain(rows, key => key.Key == "OverlongValue");
        var otherRows = await _context.Set<StoredConfigurationKey>()
            .AsNoTracking()
            .Where(key => key.ChargingStationId == otherStation.Id)
            .ToListAsync();
        Assert.Equal("other", Assert.Single(otherRows).Value);
        Assert.DoesNotContain(_getLogger.Entries.Concat(_storeLogger.Entries),
            entry => entry.Message.Contains("final", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IgnoreAuthorizationKeyValueWhenChargerReportsIt()
    {
        const string secret = "super-secret-reported-key";
        await AddStationAsync();
        var payload = $$"""
            {
              "configurationKey": [
                {"key":"  authorizationkey  ","readonly":false,"value":"{{secret}}"},
                {"key":"NormalKey","readonly":true,"value":"normal"}
              ]
            }
            """;
        var command = new GetConfigurationCommand(_getLogger, _store);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-get", payload));

        Assert.False(outcome.Failed);
        var stored = Assert.Single(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
        Assert.Equal("NormalKey", stored.Key);
        var listed = await _store.ListStoredConfigurationAsync(ClientIdentifier);
        Assert.DoesNotContain(listed, entry => entry.Key == "AuthorizationKey");
        Assert.All(
            _getLogger.Entries.Concat(_storeLogger.Entries),
            entry => Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpdateTheSameKeyWhenAConfigurationReplyIsRepeated()
    {
        await AddStationAsync();
        var command = new GetConfigurationCommand(_getLogger, _store);

        await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-1", """{"configurationKey":[{"key":"Setting","readonly":false,"value":"one"}]}"""));
        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-2", """{"configurationKey":[{"key":"SETTING","readonly":false,"value":"two"}]}"""));

        Assert.False(outcome.Failed);
        var stored = Assert.Single(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
        Assert.Equal("two", stored.Value);
        Assert.Equal("SETTING", stored.Key);
    }

    [Theory]
    [InlineData("Accepted", "Accepted", true, false, false)]
    [InlineData("RebootRequired", "RebootRequired", true, true, false)]
    [InlineData("Rejected", "Rejected", false, false, true)]
    [InlineData("NotSupported", "NotSupported", false, false, true)]
    [InlineData("NotAStatus", "Unknown", false, false, true)]
    [InlineData("1", "Unknown", false, false, true)]
    [InlineData("Accepted,Rejected", "Unknown", false, false, true)]
    public async Task ApplyChangeConfigurationReplyByStatus(
        string payloadStatus,
        string expectedInfo,
        bool expectStoredValue,
        bool expectedRebootRequired,
        bool expectedFailed)
    {
        var station = await AddStationAsync();
        var oldTime = Now.AddHours(-1);
        _context.Set<StoredConfigurationKey>().Add(new StoredConfigurationKey
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            Key = "Setting",
            Value = "old",
            ReadOnly = false,
            RebootRequired = false,
            UpdatedAt = oldTime,
        });
        _context.Set<PendingConfigurationChange>().Add(new PendingConfigurationChange
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            MessageId = "msg-change",
            Key = "Setting",
            Value = "new",
            CreatedAt = Now.AddMinutes(-1),
        });
        await _context.SaveChangesAsync();
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-change", $$"""{"status":"{{payloadStatus}}"}"""));

        Assert.Equal(expectedFailed, outcome.Failed);
        Assert.Equal(expectedInfo, outcome.Info);
        var stored = Assert.Single(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
        if (expectStoredValue)
        {
            Assert.Equal("new", stored.Value);
            Assert.Equal(expectedRebootRequired, stored.RebootRequired);
            Assert.Equal(Now, stored.UpdatedAt);
        }
        else
        {
            Assert.Equal("old", stored.Value);
            Assert.False(stored.RebootRequired);
            Assert.Equal(oldTime, stored.UpdatedAt);
        }
        Assert.Empty(await _context.Set<PendingConfigurationChange>().AsNoTracking().ToListAsync());
        Assert.DoesNotContain(_changeLogger.Entries.Concat(_storeLogger.Entries),
            entry => entry.Message.Contains("new", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IgnoreAuthorizationKeyPendingValueOnChangeConfigurationReply()
    {
        const string secret = "super-secret-pending-key";
        var station = await AddStationAsync();
        _context.Set<PendingConfigurationChange>().Add(new PendingConfigurationChange
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            MessageId = "msg-auth",
            Key = " AuthorizationKey ",
            Value = secret,
            CreatedAt = Now.AddMinutes(-1),
        });
        await _context.SaveChangesAsync();
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-auth", """{"status":"Accepted"}"""));

        Assert.False(outcome.Failed);
        Assert.Empty(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
        Assert.Empty(await _context.Set<PendingConfigurationChange>().AsNoTracking().ToListAsync());
        Assert.All(
            _changeLogger.Entries.Concat(_storeLogger.Entries),
            entry => Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Accepted", "Accept", "Accepted", false)]
    [InlineData("Rejected", "Reject", "Rejected", true)]
    [InlineData("NotSupported", "Reject", "NotSupported", true)]
    [InlineData("RebootRequired", "None", "RebootRequired", false)]
    [InlineData("NotAStatus", "None", "Unknown", true)]
    [InlineData("1", "None", "Unknown", true)]
    public async Task RouteRotationRepliesByMessageIdWithoutUsingOcppStatusesInTheKernel(
        string payloadStatus,
        string expectedCall,
        string expectedInfo,
        bool expectedFailed)
    {
        await AddStationAsync();
        _rotations
            .Setup(r => r.AcceptRotationAsync(ClientIdentifier, "msg-rotation", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _rotations
            .Setup(r => r.RejectRotationAsync(ClientIdentifier, "msg-rotation", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-rotation", $$"""{"status":"{{payloadStatus}}"}"""));

        Assert.Equal(expectedFailed, outcome.Failed);
        Assert.Equal(expectedInfo, outcome.Info);
        _rotations.Verify(
            r => r.AcceptRotationAsync(ClientIdentifier, "msg-rotation", It.IsAny<CancellationToken>()),
            expectedCall == "Accept" ? Times.Once() : Times.Never());
        _rotations.Verify(
            r => r.RejectRotationAsync(ClientIdentifier, "msg-rotation", It.IsAny<CancellationToken>()),
            expectedCall == "Reject" ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task KeepRotationPendingWhenTheReplyIsUnreadableOrACallError()
    {
        await AddStationAsync();
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        var unreadable = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-rotation", null));
        await command.HandleError(
            ClientIdentifier,
            new OcppCallError("msg-rotation", "GenericError", "echoed key")); 

        Assert.True(unreadable.Failed);
        _rotations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IgnoreARepeatedChangeConfigurationReplyWithoutAPendingChange()
    {
        await AddStationAsync();
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("missing-message", """{"status":"Accepted"}"""));

        Assert.False(outcome.Failed);
        Assert.Equal("Accepted", outcome.Info);
        Assert.Empty(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task DeletePendingChangeWhenTheReplyCannotBeRead()
    {
        var station = await AddStationAsync();
        _context.Set<PendingConfigurationChange>().Add(new PendingConfigurationChange
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            MessageId = "msg-change",
            Key = "Setting",
            Value = "new",
            CreatedAt = Now.AddMinutes(-1),
        });
        await _context.SaveChangesAsync();
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-change", null));

        Assert.True(outcome.Failed);
        Assert.Empty(await _context.Set<PendingConfigurationChange>().AsNoTracking().ToListAsync());
        Assert.Empty(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task DeletePendingChangeWhenTheChargerReturnsACallError()
    {
        var station = await AddStationAsync();
        _context.Set<PendingConfigurationChange>().Add(new PendingConfigurationChange
        {
            Id = Guid.NewGuid(),
            ChargingStationId = station.Id,
            MessageId = "msg-change",
            Key = "Setting",
            Value = "new",
            CreatedAt = Now.AddMinutes(-1),
        });
        await _context.SaveChangesAsync();
        var command = new ChangeConfigurationCommand(_changeLogger, _store, _rotations.Object);

        await ((Medinilla.Core.Routing.IOcppChargerCommand)command).HandleError(
            ClientIdentifier,
            new OcppCallError("msg-change", "GenericError", "failed"));

        Assert.Empty(await _context.Set<PendingConfigurationChange>().AsNoTracking().ToListAsync());
        Assert.Empty(await _context.Set<StoredConfigurationKey>().AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData("Accepted", "Accepted", false)]
    [InlineData("Scheduled", "Scheduled", false)]
    [InlineData("Rejected", "Rejected", true)]
    [InlineData("SomethingNew", "Unknown", true)]
    public async Task EvaluateChangeAvailabilityRepliesIncludingScheduled(
        string payloadStatus,
        string expectedInfo,
        bool expectedFailed)
    {
        var command = new ChangeAvailabilityCommand(NullLogger<ChangeAvailabilityCommand>.Instance);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg", $$"""{"status":"{{payloadStatus}}"}"""));

        Assert.Equal(expectedFailed, outcome.Failed);
        Assert.Equal(expectedInfo, outcome.Info);
    }

    [Theory]
    [InlineData("Unlocked", "Unlocked", false)]
    [InlineData("UnlockFailed", "UnlockFailed", true)]
    [InlineData("NotSupported", "NotSupported", true)]
    [InlineData("SomethingNew", "Unknown", true)]
    public async Task EvaluateUnlockConnectorReplies(
        string payloadStatus,
        string expectedInfo,
        bool expectedFailed)
    {
        var command = new UnlockConnectorCommand(NullLogger<UnlockConnectorCommand>.Instance);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg", $$"""{"status":"{{payloadStatus}}"}"""));

        Assert.Equal(expectedFailed, outcome.Failed);
        Assert.Equal(expectedInfo, outcome.Info);
    }

    [Theory]
    [InlineData("Accepted", "Accepted", false)]
    [InlineData("Rejected", "Rejected", true)]
    [InlineData("SomethingNew", "Unknown", true)]
    public async Task EvaluateClearCacheReplies(
        string payloadStatus,
        string expectedInfo,
        bool expectedFailed)
    {
        var command = new ClearCacheCommand(NullLogger<ClearCacheCommand>.Instance);

        var outcome = await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg", $$"""{"status":"{{payloadStatus}}"}"""));

        Assert.Equal(expectedFailed, outcome.Failed);
        Assert.Equal(expectedInfo, outcome.Info);
    }

    [Fact]
    public async Task CountAMissingStatusAsAFailureWithoutThrowing()
    {
        var availability = new ChangeAvailabilityCommand(NullLogger<ChangeAvailabilityCommand>.Instance);
        var unlock = new UnlockConnectorCommand(NullLogger<UnlockConnectorCommand>.Instance);
        var clearCache = new ClearCacheCommand(NullLogger<ClearCacheCommand>.Instance);

        var availabilityOutcome = await availability.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-1", "{}"));
        var unlockOutcome = await unlock.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-2", "{}"));
        var clearCacheOutcome = await clearCache.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-3", "{}"));

        Assert.True(availabilityOutcome.Failed);
        Assert.Equal("Unknown", availabilityOutcome.Info);
        Assert.True(unlockOutcome.Failed);
        Assert.Equal("Unknown", unlockOutcome.Info);
        Assert.True(clearCacheOutcome.Failed);
        Assert.Equal("Unknown", clearCacheOutcome.Info);
    }

    [Fact]
    public async Task StoreTheOtherSettingsWhenOneEntryIsIncomplete()
    {
        var station = await AddStationAsync();
        var command = new GetConfigurationCommand(_getLogger, _store);

        var outcome = await command.HandleResponse(ClientIdentifier, new OcppCallResult("msg-get", """
            {"configurationKey":[
              {"value":"no name","readonly":false},
              {"key":"NoReadonly","value":"1"},
              {"key":"Complete","readonly":true,"value":"2"}
            ]}
            """));

        Assert.False(outcome.Failed);
        var rows = await _context.Set<StoredConfigurationKey>()
            .AsNoTracking()
            .Where(key => key.ChargingStationId == station.Id)
            .OrderBy(key => key.Key)
            .ToListAsync();
        Assert.Equal(["Complete", "NoReadonly"], rows.Select(row => row.Key));
        Assert.Equal([true, false], rows.Select(row => row.ReadOnly));
    }

    [Fact]
    public async Task ClearTheRebootRequiredFlagOfOneStationOnly()
    {
        var station = await AddStationAsync();
        var other = await AddStationAsync("station-2");
        foreach (var owner in new[] { station, other })
        {
            _context.Add(new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = owner.Id,
                Key = "HeartbeatInterval",
                Value = "60",
                RebootRequired = true,
                UpdatedAt = Now,
            });
        }
        await _context.SaveChangesAsync();

        await _store.ClearRebootRequiredAsync(ClientIdentifier);

        Assert.False(Assert.Single(await _store.ListStoredConfigurationAsync(ClientIdentifier)).RebootRequired);
        Assert.True(Assert.Single(await _store.ListStoredConfigurationAsync("station-2")).RebootRequired);
    }

    private async Task<ChargingStation> AddStationAsync(string clientIdentifier = ClientIdentifier)
    {
        var account = new Account { Id = Guid.NewGuid(), Name = "Test account" };
        account.Settings = new AccountSettings
        {
            AccountId = account.Id,
            Account = account,
            AllowedMeasurands = string.Empty,
        };
        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Account = account,
            ClientIdentifier = clientIdentifier,
            Model = "Test model",
            Vendor = "Test vendor",
            LatestBootNotificationReason = "PowerUp",
        };
        _context.Add(station);
        await _context.SaveChangesAsync();
        return station;
    }

    public void Dispose() => _context.Dispose();

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [new Ocpp16EntityModelContributor()])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }
}
