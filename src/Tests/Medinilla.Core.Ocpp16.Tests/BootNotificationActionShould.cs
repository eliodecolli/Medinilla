using System.Text.Json;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp16.Tests;

public class BootNotificationActionShould
{
    private readonly Mock<IChargingStationBootingService> _service = new();
    private readonly Mock<IOcpp16ConfigurationStore> _configurationStore = new();
    private readonly FakeTimeProvider _timeProvider =
        new(new DateTimeOffset(2026, 1, 2, 15, 0, 0, TimeSpan.Zero));

    private BootNotificationAction CreateAction() => new(
        _service.Object,
        _configurationStore.Object,
        NullLogger<BootNotificationAction>.Instance,
        _timeProvider);

    [Fact]
    public async Task MapTheBootAndReturnAnAcceptedResponseMatchingTheSchema()
    {
        ChargerBoot? captured = null;
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .Callback<string, ChargerBoot>((_, boot) => captured = boot)
            .ReturnsAsync(BootupResult.FirstBoot);
        var call = CreateCall("""
            {
              "chargePointVendor": "Vendor",
              "chargePointModel": "Model",
              "chargePointSerialNumber": "cp-serial",
              "chargeBoxSerialNumber": "cb-serial",
              "firmwareVersion": "1.2.3",
              "iccid": "iccid-1",
              "imsi": "imsi-1",
              "meterType": "meter",
              "meterSerialNumber": "meter-serial"
            }
            """);

        var result = await CreateAction().Execute(call, "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var root = ResponseSchemaAssertions.AssertMatches("BootNotificationResponse", result.Result.Payload);
        Assert.Equal("2026-01-02T15:00:00Z", root.GetProperty("currentTime").GetString());
        var response = JsonSerializer.Deserialize<BootNotificationResponse>(
            result.Result.Payload!,
            OcppPayloadSerializer.PayloadJsonOptions)!;
        Assert.Equal(RegistrationStatusEnum.Accepted, response.Status);
        Assert.Equal(ChargerBootDefaults.IntervalSeconds, response.Interval);
        Assert.NotNull(captured);
        Assert.Null(captured.Reason);
        Assert.Equal("Vendor", captured.Vendor);
        Assert.Equal("Model", captured.Model);
        Assert.Equal("cp-serial", captured.SerialNumber);
        Assert.Equal("1.2.3", captured.FirmwareVersion);
    }

    [Theory]
    [InlineData("cp-serial", "cb-serial", "cp-serial")]
    [InlineData(null, "cb-serial", "cb-serial")]
    [InlineData("", "cb-serial", "cb-serial")]
    [InlineData(null, null, null)]
    public async Task PreferChargePointSerialNumberAndFallBackToChargeBoxSerialNumber(
        string? chargePointSerialNumber,
        string? chargeBoxSerialNumber,
        string? expectedSerialNumber)
    {
        ChargerBoot? captured = null;
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .Callback<string, ChargerBoot>((_, boot) => captured = boot)
            .ReturnsAsync(BootupResult.Ok);
        var request = new BootNotificationRequest
        {
            ChargePointVendor = "Vendor",
            ChargePointModel = "Model",
            ChargePointSerialNumber = chargePointSerialNumber,
            ChargeBoxSerialNumber = chargeBoxSerialNumber,
        };

        var result = await CreateAction().Execute(
            CreateCall(OcppPayloadSerializer.SerializePayload(request)),
            "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(captured);
        Assert.Equal(expectedSerialNumber, captured.SerialNumber);
    }

    [Fact]
    public async Task AcceptTheBootWhenTheRebootRequiredSettingsCannotBeCleared()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .ReturnsAsync(BootupResult.Ok);
        _configurationStore.Setup(s => s.ClearRebootRequiredAsync("station-1"))
            .ThrowsAsync(new InvalidOperationException("database"));

        var result = await CreateAction().Execute(
            CreateCall("""{"chargePointVendor":"Vendor","chargePointModel":"Model"}"""),
            "station-1");

        Assert.Contains("Accepted", result.Result!.Payload);
        _configurationStore.Verify(s => s.ClearRebootRequiredAsync("station-1"), Times.Once);
    }

    [Fact]
    public async Task LeaveTheRebootRequiredSettingsWhenTheBootIsRejected()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .ReturnsAsync(BootupResult.Rejected);

        await CreateAction().Execute(
            CreateCall("""{"chargePointVendor":"Vendor","chargePointModel":"Model"}"""),
            "station-1");

        _configurationStore.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IgnoreUnknownFieldsAndAcceptOverlongValues()
    {
        var vendor = new string('V', 25);
        var model = new string('M', 25);
        ChargerBoot? captured = null;
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .Callback<string, ChargerBoot>((_, boot) => captured = boot)
            .ReturnsAsync(BootupResult.Ok);
        var call = CreateCall($$"""
            {
              "chargePointVendor": "{{vendor}}",
              "chargePointModel": "{{model}}",
              "unknownField": "ignored",
              "nestedUnknown": { "value": true }
            }
            """);

        var result = await CreateAction().Execute(call, "station-1");

        Assert.Null(result.Error);
        ResponseSchemaAssertions.AssertMatches("BootNotificationResponse", result.Result!.Payload);
        Assert.NotNull(captured);
        Assert.Equal(vendor, captured.Vendor);
        Assert.Equal(model, captured.Model);
    }

    [Fact]
    public async Task ReturnRejectedWithANonZeroIntervalWhenTheServiceRejectsTheBoot()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .ReturnsAsync(BootupResult.Rejected);

        var result = await CreateAction().Execute(
            CreateCall("""{"chargePointVendor":"Vendor","chargePointModel":"Model"}"""),
            "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var root = ResponseSchemaAssertions.AssertMatches("BootNotificationResponse", result.Result.Payload);
        Assert.Equal("2026-01-02T15:00:00Z", root.GetProperty("currentTime").GetString());
        var response = JsonSerializer.Deserialize<BootNotificationResponse>(
            result.Result.Payload!,
            OcppPayloadSerializer.PayloadJsonOptions)!;
        Assert.Equal(RegistrationStatusEnum.Rejected, response.Status);
        Assert.True(response.Interval > 0);
    }

    [Fact]
    public async Task ReturnRejectedWithANonZeroIntervalWhenTheBootFails()
    {
        _service.Setup(s => s.ProcessBootup("station-1", It.IsAny<ChargerBoot>()))
            .ThrowsAsync(new InvalidOperationException("boot failed"));

        var result = await CreateAction().Execute(
            CreateCall("""{"chargePointVendor":"Vendor","chargePointModel":"Model"}"""),
            "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var root = ResponseSchemaAssertions.AssertMatches("BootNotificationResponse", result.Result.Payload);
        Assert.Equal("2026-01-02T15:00:00Z", root.GetProperty("currentTime").GetString());
        var response = JsonSerializer.Deserialize<BootNotificationResponse>(
            result.Result.Payload!,
            OcppPayloadSerializer.PayloadJsonOptions)!;
        Assert.Equal(RegistrationStatusEnum.Rejected, response.Status);
        Assert.True(response.Interval > 0);
    }

    [Fact]
    public async Task ThrowTheDedicatedPayloadExceptionWhenARequiredFieldIsMissing()
    {
        var call = CreateCall("""{"chargePointModel":"Model"}""");

        await Assert.ThrowsAsync<InvalidOcppPayloadException>(
            () => CreateAction().Execute(call, "station-1"));

        _service.Verify(s => s.ProcessBootup(It.IsAny<string>(), It.IsAny<ChargerBoot>()), Times.Never);
    }

    private static OcppCallRequest CreateCall(string payload) =>
        new("message-1", OcppActionNames.BootNotification, payload);

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
