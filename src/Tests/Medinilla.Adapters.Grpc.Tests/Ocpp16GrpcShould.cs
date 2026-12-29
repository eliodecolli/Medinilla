using Medinilla.Adapters.Grpc.Contracts;
using Medinilla.Adapters.Grpc.Contracts.Service;
using Medinilla.Adapters.Grpc.Services;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Medinilla.Adapters.Grpc.Tests;

public class Ocpp16GrpcShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private readonly Mock<IOcpp16ConfigurationOperations> _operations = new(MockBehavior.Strict);
    private readonly Mock<ILogger<Ocpp16Grpc>> _logger = new();
    private readonly ServiceProvider _provider;
    private readonly Ocpp16Grpc _service;

    public Ocpp16GrpcShould()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _operations.Object);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _service = new Ocpp16Grpc(_logger.Object, _provider);
    }

    [Fact]
    public async Task MapEveryCallAndReturnCorrelationId()
    {
        string? getMessageId = null;
        IReadOnlyList<string>? getKeys = null;
        string? changeMessageId = null;
        string? changeKey = null;
        string? changeValue = null;
        string? unlockMessageId = null;
        int? unlockConnectorId = null;
        string? availabilityMessageId = null;
        int? availabilityConnectorId = null;
        string? clearMessageId = null;

        _operations.Setup(o => o.GetConfigurationAsync(
                ClientIdentifier,
                It.IsAny<IReadOnlyList<string>?>(),
                It.IsAny<string>()))
            .Callback<string, IReadOnlyList<string>?, string>((_, keys, messageId) =>
            {
                getKeys = keys;
                getMessageId = messageId;
            })
            .Returns(Task.CompletedTask);
        _operations.Setup(o => o.ChangeConfigurationAsync(
                ClientIdentifier,
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()))
            .Callback<string, string, string, string>((_, key, value, messageId) =>
            {
                changeKey = key;
                changeValue = value;
                changeMessageId = messageId;
            })
            .Returns(Task.CompletedTask);
        _operations.Setup(o => o.UnlockConnectorAsync(
                ClientIdentifier,
                It.IsAny<int>(),
                It.IsAny<string>()))
            .Callback<string, int, string>((_, connectorId, messageId) =>
            {
                unlockConnectorId = connectorId;
                unlockMessageId = messageId;
            })
            .Returns(Task.CompletedTask);
        _operations.Setup(o => o.ChangeAvailabilityAsync(
                ClientIdentifier,
                It.IsAny<int>(),
                It.IsAny<AvailabilityTypeEnum>(),
                It.IsAny<string>()))
            .Callback<string, int, AvailabilityTypeEnum, string>((_, connectorId, _, messageId) =>
            {
                availabilityConnectorId = connectorId;
                availabilityMessageId = messageId;
            })
            .Returns(Task.CompletedTask);
        _operations.Setup(o => o.ClearCacheAsync(ClientIdentifier, It.IsAny<string>()))
            .Callback<string, string>((_, messageId) => clearMessageId = messageId)
            .Returns(Task.CompletedTask);

        var get = await _service.GetConfiguration(new GetConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
            Key = { "HeartbeatInterval", "MeterValueSampleInterval" },
        }, null!);
        Assert.False(get.Error.HasError);
        Assert.True(Guid.TryParse(get.CorrelationId, out _));
        Assert.Equal(get.CorrelationId, getMessageId);
        Assert.Equal(["HeartbeatInterval", "MeterValueSampleInterval"], getKeys);

        getKeys = null;
        var getAll = await _service.GetConfiguration(new GetConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        Assert.False(getAll.Error.HasError);
        Assert.Null(getKeys);

        var change = await _service.ChangeConfiguration(new ChangeConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
            Key = "HeartbeatInterval",
            Value = "60",
        }, null!);
        Assert.False(change.Error.HasError);
        Assert.True(Guid.TryParse(change.CorrelationId, out _));
        Assert.Equal(change.CorrelationId, changeMessageId);
        Assert.Equal("HeartbeatInterval", changeKey);
        Assert.Equal("60", changeValue);

        var unlock = await _service.UnlockConnector(new UnlockConnectorRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 2,
        }, null!);
        Assert.False(unlock.Error.HasError);
        Assert.True(Guid.TryParse(unlock.CorrelationId, out _));
        Assert.Equal(unlock.CorrelationId, unlockMessageId);
        Assert.Equal(2, unlockConnectorId);

        var availability = await _service.ChangeAvailability(new ChangeAvailabilityRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 0,
            Type = AvailabilityType.Operative,
        }, null!);
        Assert.False(availability.Error.HasError);
        Assert.True(Guid.TryParse(availability.CorrelationId, out _));
        Assert.Equal(availability.CorrelationId, availabilityMessageId);
        Assert.Equal(0, availabilityConnectorId);

        var clear = await _service.ClearCache(new ClearCacheRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        Assert.False(clear.Error.HasError);
        Assert.True(Guid.TryParse(clear.CorrelationId, out _));
        Assert.Equal(clear.CorrelationId, clearMessageId);
    }

    [Theory]
    [InlineData(AvailabilityType.Inoperative, AvailabilityTypeEnum.Inoperative)]
    [InlineData(AvailabilityType.Operative, AvailabilityTypeEnum.Operative)]
    public async Task MapAvailabilityTypes(
        AvailabilityType type,
        AvailabilityTypeEnum expectedType)
    {
        _operations.Setup(o => o.ChangeAvailabilityAsync(
                ClientIdentifier,
                1,
                expectedType,
                It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        var response = await _service.ChangeAvailability(new ChangeAvailabilityRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 1,
            Type = type,
        }, null!);

        Assert.False(response.Error.HasError);
        _operations.Verify(o => o.ChangeAvailabilityAsync(
            ClientIdentifier,
            1,
            expectedType,
            It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task RejectAnUnspecifiedAvailabilityType()
    {
        var response = await _service.ChangeAvailability(new ChangeAvailabilityRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 1,
            Type = AvailabilityType.Unspecified,
        }, null!);

        Assert.True(response.Error.HasError);
        Assert.Contains("type", response.Error.Message);
        Assert.Contains(OcppProtocols.Ocpp16, response.Error.Message);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
        _operations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreserveTheProtocolNotSupportedErrorForEveryCall()
    {
        const string message = "Charger 'station-1' is connected with protocol 'ocpp2.0.1', but action requires protocol 'ocpp1.6'.";
        var exception = new OcppProtocolNotSupportedException(OcppProtocols.Ocpp201, message);
        _operations.Setup(o => o.GetConfigurationAsync(
                ClientIdentifier, It.IsAny<IReadOnlyList<string>?>(), It.IsAny<string>()))
            .ThrowsAsync(exception);
        _operations.Setup(o => o.ChangeConfigurationAsync(
                ClientIdentifier, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(exception);
        _operations.Setup(o => o.UnlockConnectorAsync(
                ClientIdentifier, It.IsAny<int>(), It.IsAny<string>()))
            .ThrowsAsync(exception);
        _operations.Setup(o => o.ChangeAvailabilityAsync(
                ClientIdentifier, It.IsAny<int>(), It.IsAny<AvailabilityTypeEnum>(), It.IsAny<string>()))
            .ThrowsAsync(exception);
        _operations.Setup(o => o.ClearCacheAsync(ClientIdentifier, It.IsAny<string>()))
            .ThrowsAsync(exception);

        var get = await _service.GetConfiguration(new GetConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        var change = await _service.ChangeConfiguration(new ChangeConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
            Key = "Key",
            Value = "Value",
        }, null!);
        var unlock = await _service.UnlockConnector(new UnlockConnectorRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 1,
        }, null!);
        var availability = await _service.ChangeAvailability(new ChangeAvailabilityRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 1,
            Type = AvailabilityType.Operative,
        }, null!);
        var clear = await _service.ClearCache(new ClearCacheRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);

        foreach (var (error, correlationId) in new[]
                 {
                     (get.Error, get.CorrelationId),
                     (change.Error, change.CorrelationId),
                     (unlock.Error, unlock.CorrelationId),
                     (availability.Error, availability.CorrelationId),
                     (clear.Error, clear.CorrelationId),
                 })
        {
            Assert.True(error.HasError);
            Assert.Equal(message, error.Message);
            Assert.True(Guid.TryParse(correlationId, out _));
        }
    }

    [Fact]
    public async Task PreserveNotConnectedAndArgumentErrors()
    {
        _operations.Setup(o => o.ChangeConfigurationAsync(
                ClientIdentifier, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new ChargerNotConnectedException(ClientIdentifier));
        _operations.Setup(o => o.UnlockConnectorAsync(
                ClientIdentifier, It.IsAny<int>(), It.IsAny<string>()))
            .ThrowsAsync(new InvalidChargerCommandException("connector_id must be at least 1 for OCPP protocol 'ocpp1.6'."));

        var change = await _service.ChangeConfiguration(new ChangeConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
            Key = "Key",
            Value = "Value",
        }, null!);
        var unlock = await _service.UnlockConnector(new UnlockConnectorRequest
        {
            ClientIdentifier = ClientIdentifier,
            ConnectorId = 0,
        }, null!);

        Assert.True(change.Error.HasError);
        Assert.Contains("NotConnected", change.Error.Message);
        Assert.True(Guid.TryParse(change.CorrelationId, out _));
        Assert.True(unlock.Error.HasError);
        Assert.Equal("connector_id must be at least 1 for OCPP protocol 'ocpp1.6'.", unlock.Error.Message);
        Assert.True(Guid.TryParse(unlock.CorrelationId, out _));
    }

    [Fact]
    public async Task ListStoredConfigurationMapsStoredEntries()
    {
        var updatedAt = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        _operations.Setup(o => o.ListStoredConfigurationAsync(ClientIdentifier))
            .ReturnsAsync(
            [
                new StoredConfigurationEntry("KeyWithValue", "value", true, true, updatedAt),
                new StoredConfigurationEntry("KeyWithoutValue", null, false, false, updatedAt),
            ]);

        var response = await _service.ListStoredConfiguration(new ListStoredConfigurationRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);

        Assert.False(response.Error.HasError);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
        Assert.Equal(2, response.ConfigurationKey.Count);
        var withValue = Assert.Single(response.ConfigurationKey, key => key.Key == "KeyWithValue");
        Assert.Equal("value", withValue.Value);
        Assert.True(withValue.ReadOnly);
        Assert.True(withValue.RebootRequired);
        Assert.Equal(updatedAt, withValue.UpdatedAt.ToDateTime());
        var withoutValue = Assert.Single(response.ConfigurationKey, key => key.Key == "KeyWithoutValue");
        Assert.False(withoutValue.HasValue);
        Assert.False(withoutValue.ReadOnly);
        Assert.False(withoutValue.RebootRequired);
        _operations.Verify(o => o.ListStoredConfigurationAsync(ClientIdentifier), Times.Once);
        _operations.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotateAuthorizationKeyForwardsReplacePendingAndReturnsOnlyCorrelationId(bool replacePending)
    {
        string? messageId = null;
        var seenReplace = false;
        _operations.Setup(o => o.RotateAuthorizationKeyAsync(
                ClientIdentifier,
                replacePending,
                It.IsAny<string>()))
            .Callback<string, bool, string>((_, replace, id) =>
            {
                seenReplace = replace;
                messageId = id;
            })
            .Returns(Task.CompletedTask);

        var response = await _service.RotateAuthorizationKey(new RotateAuthorizationKeyRequest
        {
            ClientIdentifier = ClientIdentifier,
            ReplacePending = replacePending,
        }, null!);

        Assert.False(response.Error.HasError);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
        Assert.Equal(response.CorrelationId, messageId);
        Assert.Equal(replacePending, seenReplace);
    }

    [Fact]
    public async Task ReturnAConflictWithoutLeakingAKeyWhenARotationIsAlreadyPending()
    {
        _operations.Setup(o => o.RotateAuthorizationKeyAsync(
                ClientIdentifier,
                false,
                It.IsAny<string>()))
            .ThrowsAsync(new ProvisioningConflictException(
                "A key rotation is already pending for 'station-1'. Set replace_pending to replace it."));

        var response = await _service.RotateAuthorizationKey(new RotateAuthorizationKeyRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);

        Assert.True(response.Error.HasError);
        Assert.Contains("replace_pending", response.Error.Message);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
    }

    public void Dispose() => _provider.Dispose();
}
