using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class DataTransferResponse
{
    public required DataTransferStatusEnum Status { get; init; }

    public string? Data { get; init; }
}
