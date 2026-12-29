namespace Medinilla.Core.Services;

public sealed record ChargerBoot(
    string? Reason,
    string Vendor,
    string Model,
    string? SerialNumber = null,
    string? FirmwareVersion = null);
