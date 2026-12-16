using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OcppChargingStation = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.ChargingStation;

namespace Medinilla.Core.Ocpp201.Tests;

public class BootNotificationActionShould
{
    private readonly Mock<IChargingStationBootingService> _service = new();

    private BootNotificationAction CreateAction() => new(
        _service.Object,
        NullLogger<BootNotificationAction>.Instance);

    [Fact]
    public async Task ReturnAcceptedWhenTheServiceProcessesTheBoot()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<BootNotificationRequest>()))
            .ReturnsAsync(BootupResult.Ok);

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var response = result.Result.As<BootNotificationResponse>();
        Assert.Equal(RegistrationStatusEnum.Accepted, response.Status);
        Assert.Equal(BootReasonCode.BootOk.Code, response.StatusInfo.ReasonCode);
    }

    [Fact]
    public async Task ReturnRejectedWhenTheServiceFailsToProcessTheBoot()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<BootNotificationRequest>()))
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
}
