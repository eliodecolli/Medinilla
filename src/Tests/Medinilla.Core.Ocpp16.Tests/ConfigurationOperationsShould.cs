using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp16.Tests;

public class ConfigurationOperationsShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContext _context;
    private readonly Mock<IOcppCallRouter> _router = new(MockBehavior.Strict);
    private readonly RecordingLogger<Ocpp16ConfigurationStore> _storeLogger = new();
    private readonly Ocpp16ConfigurationStore _store;
    private readonly Mock<IChargerCredentialRotationService> _rotations = new();
    private readonly Ocpp16ConfigurationOperations _operations;
    private OcppCallRequest? _submitted;

    public ConfigurationOperationsShould()
    {
        _router.Setup(r => r.EnsureReachableAsync(
                It.IsAny<string>(),
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _store = new Ocpp16ConfigurationStore(
            _storeLogger,
            _context,
            new ConflictRetry(_context),
            new FixedTimeProvider(Now));
        _operations = new Ocpp16ConfigurationOperations(_store, _router.Object, _rotations.Object);
    }

    [Fact]
    public async Task SendGetConfigurationMatchingTheSchema()
    {
        CaptureSubmission();

        await _operations.GetConfigurationAsync(
            ClientIdentifier,
            ["HeartbeatInterval", "MeterValueSampleInterval"],
            "msg-get");

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.GetConfiguration, _submitted.Action);
        Assert.Equal("msg-get", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches("GetConfiguration", _submitted.Payload);
        Assert.Equal(
            ["HeartbeatInterval", "MeterValueSampleInterval"],
            root.GetProperty("key").EnumerateArray().Select(key => key.GetString()).ToArray());

        _submitted = null;
        await _operations.GetConfigurationAsync(ClientIdentifier, null, "msg-get-all");

        Assert.NotNull(_submitted);
        RequestSchemaAssertions.AssertMatches("GetConfiguration", _submitted.Payload);
        Assert.Equal("{}", _submitted.Payload);
    }

    [Fact]
    public async Task RejectGetConfigurationKeysOverTheSchemaLimit()
    {
        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.GetConfigurationAsync(
                ClientIdentifier,
                [new string('K', 51)],
                "msg-get"));

        Assert.Contains("key", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
    }

    [Fact]
    public async Task SendChangeConfigurationMatchingTheSchemaAndStorePendingBeforeSending()
    {
        await AddStationAsync();
        PendingConfigurationChange? pendingDuringSend = null;
        _router.Setup(r => r.SubmitCallAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, OcppCallRequest, CancellationToken>((_, call, _) =>
            {
                _submitted = call;
                pendingDuringSend = _context.Set<PendingConfigurationChange>()
                    .AsNoTracking()
                    .FirstOrDefault();
            })
            .Returns(Task.CompletedTask);

        await _operations.ChangeConfigurationAsync(
            ClientIdentifier,
            "HeartbeatInterval",
            "60",
            "msg-change");

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.ChangeConfiguration, _submitted.Action);
        var root = RequestSchemaAssertions.AssertMatches("ChangeConfiguration", _submitted.Payload);
        Assert.Equal("HeartbeatInterval", root.GetProperty("key").GetString());
        Assert.Equal("60", root.GetProperty("value").GetString());
        Assert.NotNull(pendingDuringSend);
        Assert.Equal("msg-change", pendingDuringSend.MessageId);
        Assert.Equal("HeartbeatInterval", pendingDuringSend.Key);
        Assert.Equal("60", pendingDuringSend.Value);
        var pending = Assert.Single(_context.Set<PendingConfigurationChange>().AsNoTracking());
        Assert.Equal("msg-change", pending.MessageId);
    }

    [Fact]
    public async Task RemoveTheWaitingChangeWhenSendingFails()
    {
        await AddStationAsync();
        PendingConfigurationChange? pendingDuringSend = null;
        _router.Setup(r => r.SubmitCallAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Returns<string, OcppCallRequest, CancellationToken>((_, _, _) =>
            {
                pendingDuringSend = _context.Set<PendingConfigurationChange>()
                    .AsNoTracking()
                    .FirstOrDefault();
                return Task.FromException(new ChargerNotConnectedException(ClientIdentifier));
            });

        await Assert.ThrowsAsync<ChargerNotConnectedException>(
            () => _operations.ChangeConfigurationAsync(
                ClientIdentifier,
                "HeartbeatInterval",
                "60",
                "msg-change"));

        Assert.NotNull(pendingDuringSend);
        Assert.Empty(_context.Set<PendingConfigurationChange>().AsNoTracking());
    }

    [Theory]
    [InlineData("AuthorizationKey")]
    [InlineData("authorizationkey")]
    [InlineData("  AUTHORIZATIONKEY  ")]
    public async Task RejectAuthorizationKeyForChangeConfigurationInAnyCasing(string key)
    {
        await AddStationAsync();

        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ChangeConfigurationAsync(
                ClientIdentifier,
                key,
                "secret",
                "msg-change"));

        Assert.Contains("RotateAuthorizationKey", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
        Assert.Empty(_context.Set<PendingConfigurationChange>().AsNoTracking());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task RejectAnEmptyKey(string key)
    {
        await Assert.ThrowsAsync<InvalidChargerCommandException>(() =>
            _operations.ChangeConfigurationAsync(ClientIdentifier, key, "1", "msg-change"));
        await Assert.ThrowsAsync<InvalidChargerCommandException>(() =>
            _operations.GetConfigurationAsync(ClientIdentifier, [key], "msg-get"));

        Assert.Null(_submitted);
        Assert.Empty(_context.Set<PendingConfigurationChange>());
    }

    [Fact]
    public async Task EnforceKeyAndValueLimitsForChangeConfiguration()
    {
        await AddStationAsync();
        CaptureSubmission();

        await _operations.ChangeConfigurationAsync(
            ClientIdentifier,
            new string('K', 50),
            new string('V', 500),
            "msg-max");

        Assert.NotNull(_submitted);
        RequestSchemaAssertions.AssertMatches("ChangeConfiguration", _submitted.Payload);

        var tooLongKey = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ChangeConfigurationAsync(
                ClientIdentifier,
                new string('K', 51),
                "value",
                "msg-key"));
        Assert.Contains("key", tooLongKey.Message);
        Assert.Contains(OcppProtocols.Ocpp16, tooLongKey.Message);

        var tooLongValue = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ChangeConfigurationAsync(
                ClientIdentifier,
                "key",
                new string('V', 501),
                "msg-value"));
        Assert.Contains("value", tooLongValue.Message);
        Assert.Contains(OcppProtocols.Ocpp16, tooLongValue.Message);
    }

    [Fact]
    public async Task DeleteOnlyPendingChangesOlderThanADayWhenAddingANewOne()
    {
        var station = await AddStationAsync();
        _context.Set<PendingConfigurationChange>().AddRange(
            new PendingConfigurationChange
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                MessageId = "old",
                Key = "OldKey",
                Value = "old",
                CreatedAt = Now.AddDays(-1).AddSeconds(-1),
            },
            new PendingConfigurationChange
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                MessageId = "recent",
                Key = "RecentKey",
                Value = "recent",
                CreatedAt = Now.AddDays(-1).AddSeconds(1),
            });
        await _context.SaveChangesAsync();
        CaptureSubmission();

        await _operations.ChangeConfigurationAsync(
            ClientIdentifier,
            "HeartbeatInterval",
            "60",
            "msg-change");

        var messageIds = _context.Set<PendingConfigurationChange>()
            .AsNoTracking()
            .Select(change => change.MessageId)
            .ToList();
        Assert.DoesNotContain("old", messageIds);
        Assert.Contains("recent", messageIds);
        Assert.Contains("msg-change", messageIds);
    }

    [Fact]
    public async Task SendUnlockConnectorMatchingTheSchema()
    {
        CaptureSubmission();

        await _operations.UnlockConnectorAsync(ClientIdentifier, 2, "msg-unlock");

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.UnlockConnector, _submitted.Action);
        Assert.Equal("msg-unlock", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches("UnlockConnector", _submitted.Payload);
        Assert.Equal(2, root.GetProperty("connectorId").GetInt32());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task RejectUnlockConnectorBelowOne(int connectorId)
    {
        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.UnlockConnectorAsync(ClientIdentifier, connectorId, "msg-unlock"));

        Assert.Contains("connector_id", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
    }

    [Theory]
    [InlineData(0, AvailabilityTypeEnum.Operative, "Operative")]
    [InlineData(1, AvailabilityTypeEnum.Inoperative, "Inoperative")]
    public async Task SendChangeAvailabilityMatchingTheSchema(
        int connectorId,
        AvailabilityTypeEnum type,
        string expectedType)
    {
        CaptureSubmission();

        await _operations.ChangeAvailabilityAsync(ClientIdentifier, connectorId, type, "msg-availability");

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.ChangeAvailability, _submitted.Action);
        Assert.Equal("msg-availability", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches("ChangeAvailability", _submitted.Payload);
        Assert.Equal(connectorId, root.GetProperty("connectorId").GetInt32());
        Assert.Equal(expectedType, root.GetProperty("type").GetString());
    }

    [Fact]
    public async Task RejectNegativeAvailabilityConnectorAndUnknownType()
    {
        var negative = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ChangeAvailabilityAsync(
                ClientIdentifier,
                -1,
                AvailabilityTypeEnum.Operative,
                "msg-availability"));
        Assert.Contains("connector_id", negative.Message);
        Assert.Contains(OcppProtocols.Ocpp16, negative.Message);

        var unknown = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ChangeAvailabilityAsync(
                ClientIdentifier,
                1,
                (AvailabilityTypeEnum)99,
                "msg-availability"));
        Assert.Contains("type", unknown.Message);
        Assert.Contains(OcppProtocols.Ocpp16, unknown.Message);
        Assert.Null(_submitted);
    }

    [Fact]
    public async Task SendClearCacheMatchingTheSchema()
    {
        CaptureSubmission();

        await _operations.ClearCacheAsync(ClientIdentifier, "msg-clear");

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.ClearCache, _submitted.Action);
        Assert.Equal("msg-clear", _submitted.MessageId);
        RequestSchemaAssertions.AssertMatches("ClearCache", _submitted.Payload);
        Assert.Equal("{}", _submitted.Payload);
    }

    [Fact]
    public async Task ListStoredConfigurationReadsTheDatabaseOnly()
    {
        var station = await AddStationAsync();
        var otherStation = await AddStationAsync("station-2");
        var updatedAt = new DateTime(2026, 10, 31, 8, 30, 0, DateTimeKind.Utc);
        _context.Set<StoredConfigurationKey>().AddRange(
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                Key = "MeterValueSampleInterval",
                Value = "60",
                ReadOnly = true,
                RebootRequired = true,
                UpdatedAt = updatedAt,
            },
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                Key = "KeyWithoutValue",
                Value = null,
                ReadOnly = false,
                RebootRequired = false,
                UpdatedAt = updatedAt,
            },
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                Key = "AuthorizationKey",
                Value = "never-return-this",
                ReadOnly = false,
                RebootRequired = false,
                UpdatedAt = updatedAt,
            },
            new StoredConfigurationKey
            {
                Id = Guid.NewGuid(),
                ChargingStationId = otherStation.Id,
                Key = "OtherKey",
                Value = "other",
                ReadOnly = false,
                RebootRequired = false,
                UpdatedAt = updatedAt,
            });
        await _context.SaveChangesAsync();

        var stored = await _operations.ListStoredConfigurationAsync(ClientIdentifier);

        Assert.Equal(2, stored.Count);
        var withValue = Assert.Single(stored, entry => entry.Key == "MeterValueSampleInterval");
        Assert.Equal("60", withValue.Value);
        Assert.True(withValue.ReadOnly);
        Assert.True(withValue.RebootRequired);
        Assert.Equal(updatedAt, withValue.UpdatedAt);
        var withoutValue = Assert.Single(stored, entry => entry.Key == "KeyWithoutValue");
        Assert.Null(withoutValue.Value);
        Assert.DoesNotContain(stored, entry => entry.Key == "AuthorizationKey");
        Assert.DoesNotContain(stored, entry => entry.Value == "never-return-this");
        _router.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotateAuthorizationKeyStoresPendingBeforeSendingA40CharacterHexKey(bool replacePending)
    {
        await AddStationAsync();
        var events = new List<string>();
        byte[]? storedKey = null;
        _rotations
            .Setup(r => r.StartRotationAsync(
                ClientIdentifier,
                It.IsAny<byte[]>(),
                "msg-rotate",
                replacePending,
                It.IsAny<CancellationToken>()))
            .Callback<string, byte[], string, bool, CancellationToken>((_, key, _, _, _) =>
            {
                events.Add("store");
                storedKey = key;
            })
            .ReturnsAsync(new ChargerKeyRotationStartResult(2, 1, true));
        _router.Setup(r => r.SubmitCallAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, OcppCallRequest, CancellationToken>((_, call, _) =>
            {
                events.Add("send");
                _submitted = call;
            })
            .Returns(Task.CompletedTask);

        await _operations.RotateAuthorizationKeyAsync(ClientIdentifier, replacePending, "msg-rotate");

        Assert.Equal(["store", "send"], events);
        Assert.NotNull(storedKey);
        Assert.Equal(20, storedKey!.Length);
        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.ChangeConfiguration, _submitted.Action);
        Assert.Equal("msg-rotate", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches("ChangeConfiguration", _submitted.Payload);
        Assert.Equal("AuthorizationKey", root.GetProperty("key").GetString());
        var hex = root.GetProperty("value").GetString()!;
        Assert.Equal(40, hex.Length);
        Assert.Equal(storedKey, Convert.FromHexString(hex));
        Assert.Empty(_context.Set<PendingConfigurationChange>().AsNoTracking());
    }

    [Theory]
    [InlineData("not-connected", true)]
    [InlineData("protocol", true)]
    [InlineData("transport", false)]
    public async Task RemovePendingRotationOnlyWhenNothingWasSent(string failure, bool expectCancel)
    {
        await AddStationAsync();
        _rotations
            .Setup(r => r.StartRotationAsync(
                ClientIdentifier,
                It.IsAny<byte[]>(),
                "msg-rotate",
                false,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChargerKeyRotationStartResult(2, 1, true));
        _rotations
            .Setup(r => r.CancelPendingRotationAsync(
                ClientIdentifier,
                "msg-rotate",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        Exception exception = failure switch
        {
            "not-connected" => new ChargerNotConnectedException(ClientIdentifier),
            "protocol" => new OcppProtocolNotSupportedException(
                OcppProtocols.Ocpp201,
                "Wrong protocol."),
            _ => new InvalidOperationException("Transport failed."),
        };
        _router.Setup(r => r.SubmitCallAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.FromException(exception));

        var thrown = await Assert.ThrowsAsync(
            exception.GetType(),
            () => _operations.RotateAuthorizationKeyAsync(ClientIdentifier, false, "msg-rotate"));

        Assert.Same(exception, thrown);
        _rotations.Verify(
            r => r.CancelPendingRotationAsync(
                ClientIdentifier,
                "msg-rotate",
                It.IsAny<CancellationToken>()),
            expectCancel ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task LeaveThePendingKeyAloneWhenTheChargerCannotBeReached()
    {
        await AddStationAsync();
        _router.Setup(r => r.EnsureReachableAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ChargerNotConnectedException(ClientIdentifier));

        await Assert.ThrowsAsync<ChargerNotConnectedException>(
            () => _operations.RotateAuthorizationKeyAsync(ClientIdentifier, true, "msg-rotate"));

        _rotations.VerifyNoOtherCalls();
        _router.Verify(r => r.SubmitCallAsync(
            It.IsAny<string>(),
            It.IsAny<OcppCallRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RotateKeyNeverAppearsInLogsOrStoredText()
    {
        var station = await AddStationAsync();
        var oldKey = System.Text.Encoding.UTF8.GetBytes("0123456789abcdef");
        var oldCredential = ChargerCredentialHasher.Create(oldKey, version: 1);
        _context.Set<ChargerCredential>().Add(new ChargerCredential
        {
            ChargingStationId = station.Id,
            Version = oldCredential.Version,
            KeyVersion = oldCredential.EffectiveKeyVersion,
            Revoked = false,
            Salt = oldCredential.Salt,
            Hash = oldCredential.Hash,
            Iterations = oldCredential.Iterations,
        });
        await _context.SaveChangesAsync();
        var notifier = new Mock<IChargerCredentialNotifier>();
        notifier
            .Setup(n => n.ChangedAsync(
                It.IsAny<string>(),
                It.IsAny<ChargerCredentialRecord>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var provisioningLog = new RecordingLogger<ChargerProvisioningService>();
        var provisioning = new ChargerProvisioningService(
            _context,
            notifier.Object,
            provisioningLog);
        var operations = new Ocpp16ConfigurationOperations(_store, _router.Object, provisioning);
        CaptureSubmission();

        await operations.RotateAuthorizationKeyAsync(ClientIdentifier, false, "msg-rotate");

        Assert.NotNull(_submitted);
        var root = RequestSchemaAssertions.AssertMatches("ChangeConfiguration", _submitted.Payload);
        var hex = root.GetProperty("value").GetString()!;
        var changeLog = new RecordingLogger<Medinilla.Core.Ocpp16.Commands.Ocpp16.ChangeConfigurationCommand>();
        var command = new Medinilla.Core.Ocpp16.Commands.Ocpp16.ChangeConfigurationCommand(
            changeLog,
            _store,
            provisioning);
        await command.HandleResponse(
            ClientIdentifier,
            new OcppCallResult("msg-rotate", """{"status":"Accepted"}"""));

        Assert.Empty(_context.Set<PendingConfigurationChange>().AsNoTracking());
        Assert.Empty(_context.Set<StoredConfigurationKey>().AsNoTracking());
        Assert.All(
            changeLog.Entries
                .Concat(_storeLogger.Entries)
                .Concat(provisioningLog.Entries),
            entry =>
            {
                Assert.DoesNotContain(hex, entry.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(
                    Convert.ToBase64String(Convert.FromHexString(hex)),
                    entry.Message,
                    StringComparison.Ordinal);
            });
        var row = await _context.Set<ChargerCredential>().AsNoTracking().SingleAsync();
        Assert.Null(row.PendingKeyVersion);
        Assert.Null(row.PendingMessageId);
        Assert.Null(row.PendingHash);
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

    private void CaptureSubmission()
    {
        _router.Setup(r => r.SubmitCallAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, OcppCallRequest, CancellationToken>((_, call, _) => _submitted = call)
            .Returns(Task.CompletedTask);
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
