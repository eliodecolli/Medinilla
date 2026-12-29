using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp16.Tests;

public class StatusNotificationActionShould
{
    private readonly Mock<IStatusNotificationService> _service = new();
    private readonly FakeTimeProvider _timeProvider =
        new(new DateTimeOffset(2026, 1, 2, 15, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task MapTheReportAndReturnAnEmptyAcknowledgementMatchingTheSchema()
    {
        ConnectorStatusReport? captured = null;
        _service.Setup(s => s.ProcessNotification("station-1", It.IsAny<ConnectorStatusReport>()))
            .Callback<string, ConnectorStatusReport>((_, report) => captured = report)
            .Returns(Task.CompletedTask);
        var call = CreateCall("""
            {
              "connectorId": 1,
              "errorCode": "OverVoltage",
              "status": "SuspendedEVSE",
              "timestamp": "2026-11-14T10:30:00Z",
              "info": "info",
              "vendorId": "vendor",
              "vendorErrorCode": "vendor-error"
            }
            """);

        var result = await CreateAction().Execute(call, "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        ResponseSchemaAssertions.AssertMatches("StatusNotificationResponse", result.Result.Payload);
        Assert.Equal("{}", result.Result.Payload);
        Assert.NotNull(captured);
        Assert.Null(captured.EvseId);
        Assert.Equal(1, captured.ConnectorId);
        Assert.Equal(ConnectorStatus.SuspendedEVSE, captured.Status);
        Assert.Equal(new DateTime(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc), captured.Timestamp);
        Assert.Equal("OverVoltage", captured.ErrorCode);
        Assert.Equal("vendor-error", captured.VendorErrorCode);
        Assert.Equal("vendor", captured.VendorId);
        Assert.Equal("info", captured.Info);
    }

    [Fact]
    public async Task MapConnectorZeroWithNoErrorAndUseServerTimeWhenTheTimestampIsMissing()
    {
        ConnectorStatusReport? captured = null;
        _service.Setup(s => s.ProcessNotification("station-1", It.IsAny<ConnectorStatusReport>()))
            .Callback<string, ConnectorStatusReport>((_, report) => captured = report)
            .Returns(Task.CompletedTask);
        var call = CreateCall("""
            {
              "connectorId": 0,
              "errorCode": "NoError",
              "status": "Available"
            }
            """);

        var result = await CreateAction().Execute(call, "station-1");

        Assert.Null(result.Error);
        ResponseSchemaAssertions.AssertMatches("StatusNotificationResponse", result.Result!.Payload);
        Assert.NotNull(captured);
        Assert.Null(captured.EvseId);
        Assert.Equal(0, captured.ConnectorId);
        Assert.Equal(ConnectorStatus.Available, captured.Status);
        Assert.Equal(new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc), captured.Timestamp);
        Assert.Null(captured.ErrorCode);
        Assert.Null(captured.VendorErrorCode);
        Assert.Null(captured.VendorId);
        Assert.Null(captured.Info);
    }

    [Fact]
    public async Task RejectAStatusValueOutsideTheOnePointSixEnum()
    {
        var call = CreateCall("""
            {
              "connectorId": 1,
              "errorCode": "NoError",
              "status": "Occupied"
            }
            """);

        await Assert.ThrowsAsync<InvalidOcppPayloadException>(
            () => CreateAction().Execute(call, "station-1"));

        _service.Verify(
            s => s.ProcessNotification(It.IsAny<string>(), It.IsAny<ConnectorStatusReport>()),
            Times.Never);
    }

    private StatusNotificationAction CreateAction() => new(
        _service.Object,
        NullLogger<StatusNotificationAction>.Instance,
        _timeProvider);

    private static OcppCallRequest CreateCall(string payload) =>
        new("message-1", OcppActionNames.StatusNotification, payload);

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
