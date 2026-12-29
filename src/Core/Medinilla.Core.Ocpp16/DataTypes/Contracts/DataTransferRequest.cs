namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class DataTransferRequest
{
    public required string VendorId { get; init; }

    public string? MessageId { get; init; }

    public string? Data { get; init; }
}
