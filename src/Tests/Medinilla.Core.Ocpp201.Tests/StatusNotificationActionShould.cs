using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp201.Tests;

public class StatusNotificationActionShould
{
    private readonly Mock<IStatusNotificationService> _service = new();

    [Fact]
    public async Task DelegateTheNotificationAndReturnAnAcknowledgement()
    {
        ConnectorStatusReport? captured = null;
        _service.Setup(s => s.ProcessNotification("station-1", It.IsAny<ConnectorStatusReport>()))
            .Callback<string, ConnectorStatusReport>((_, report) => captured = report)
            .Returns(Task.CompletedTask);

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.True(result.ReturnToCS);
        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var response = result.Result.As<StatusNotificationResponse>();
        Assert.NotNull(response);
        Assert.NotNull(captured);
        Assert.Equal(2, captured.EvseId);
        Assert.Equal(1, captured.ConnectorId);
        Assert.Equal("Available", captured.Status);
        Assert.Equal(new DateTime(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc), captured.Timestamp);
        _service.Verify(
            s => s.ProcessNotification("station-1", It.IsAny<ConnectorStatusReport>()),
            Times.Once);
    }

    [Fact]
    public async Task ReturnTheExistingErrorWhenTheChargingStationIsMissing()
    {
        _service.Setup(s => s.ProcessNotification("station-1", It.IsAny<ConnectorStatusReport>()))
            .ThrowsAsync(new AggregateRootNotFoundException("missing"));

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.True(result.ReturnToCS);
        Assert.Null(result.Result);
        Assert.NotNull(result.Error);
        Assert.Equal(OcppCallError.ErrorCodes.GenericError, result.Error.ErrorCode);
        Assert.Contains("station-1", result.Error.ErrorDescription);
    }

    private StatusNotificationAction CreateAction() =>
        new(_service.Object, NullLogger<StatusNotificationAction>.Instance);

    private static OcppCallRequest CreateCall()
    {
        var request = new StatusNotificationRequest
        {
            EvseId = 2,
            ConnectorId = 1,
            ConnectorStatus = ConnectorStatusEnum.Available,
            Timestamp = new DateTime(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc),
        };

        return new OcppCallRequest(
            "message-1",
            OcppActionNames.StatusNotification,
            OcppPayloadSerializer.SerializePayload(request));
    }
}
