namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class BootNotificationRequest
{
    public required string ChargePointVendor { get; init; }

    public required string ChargePointModel { get; init; }

    public string? ChargePointSerialNumber { get; init; }

    public string? ChargeBoxSerialNumber { get; init; }

    public string? FirmwareVersion { get; init; }

    public string? Iccid { get; init; }

    public string? Imsi { get; init; }

    public string? MeterType { get; init; }

    public string? MeterSerialNumber { get; init; }
}
