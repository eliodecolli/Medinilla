using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OcppChargingStation = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.ChargingStation;

namespace Medinilla.Core.Ocpp201.Tests;

public class BootNotificationActionShould
{
    private readonly Mock<IChargingStationBootingService> _service = new();

    private readonly FakeTimeProvider _timeProvider =
        new(new DateTimeOffset(2026, 1, 2, 15, 0, 0, TimeSpan.Zero));

    private BootNotificationAction CreateAction() => new(
        _service.Object,
        NullLogger<BootNotificationAction>.Instance,
        _timeProvider);

    [Fact]
    public async Task ReturnAcceptedWhenTheServiceProcessesTheBoot()
    {
        ChargerBoot? captured = null;
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .Callback<string, ChargerBoot>((_, boot) => captured = boot)
            .ReturnsAsync(BootupResult.Ok);

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var response = result.Result.As<BootNotificationResponse>();
        Assert.Equal(RegistrationStatusEnum.Accepted, response.Status);
        Assert.Equal(BootReasonCode.BootOk.Code, response.StatusInfo.ReasonCode);
        Assert.Contains("\"currentTime\":\"2026-01-02T15:00:00Z\"", result.Result.Payload);
        Assert.NotNull(captured);
        Assert.Equal("PowerUp", captured.Reason);
        Assert.Equal("Vendor", captured.Vendor);
        Assert.Equal("Model", captured.Model);
        Assert.Equal("serial-1", captured.SerialNumber);
        Assert.Null(captured.FirmwareVersion);
    }

    [Fact]
    public async Task ReturnRejectedWithANonZeroIntervalWhenTheServiceRejectsTheBoot()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .ReturnsAsync(BootupResult.Rejected);

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var response = result.Result.As<BootNotificationResponse>();
        Assert.Equal(RegistrationStatusEnum.Rejected, response.Status);
        Assert.Equal(BootReasonCode.BootError.Code, response.StatusInfo.ReasonCode);
        Assert.True(response.Interval > 0);
    }

    [Fact]
    public async Task ReturnRejectedWhenTheServiceFailsToProcessTheBoot()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .ThrowsAsync(new InvalidOperationException("boot failed"));

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var response = result.Result.As<BootNotificationResponse>();
        Assert.Equal(RegistrationStatusEnum.Rejected, response.Status);
        Assert.Equal(BootReasonCode.BootError.Code, response.StatusInfo.ReasonCode);
    }

    private static OcppCallRequest CreateCall()
    {
        var request = new BootNotificationRequest(
            BootReasonEnum.PowerUp,
            new OcppChargingStation
            {
                VendorName = "Vendor",
                Model = "Model",
                SerialNumber = "serial-1",
            });

        return new OcppCallRequest(
            "message-1",
            OcppActionNames.BootNotification,
            OcppPayloadSerializer.SerializePayload(request));
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
