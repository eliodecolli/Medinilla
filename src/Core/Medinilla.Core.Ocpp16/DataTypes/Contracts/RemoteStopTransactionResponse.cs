using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class RemoteStopTransactionResponse
{
    public required RemoteStartStopStatusEnum Status { get; init; }
}
